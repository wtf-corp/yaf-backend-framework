using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Idempotency;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Idempotency;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

// The claim of an idempotency key on PostgreSQL, as the runtime role (04 §6; 08 §3 Idempotency; plan 0038, Q3, T14): the lock of the
// tenant's key is taken without waiting, so a second transaction with the key learns at once that the first is still running, and the row
// it then reads is the one the first committed.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class IdempotencyClaimTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    // The class id of the lock, pinned here so that a change to it is seen.
    private const int LockClass = 0x59414649;
    private const string Key = "key-0001";
    private const string Request = "tests.enrol";

    private static readonly byte[] s_hash = [1, 2, 3];
    private static readonly StoredIdempotencyResult s_result = new("""{"id":1}"""u8.ToArray(), "Public", protectedKeyId: null);
    private static readonly StoredIdempotencyResult s_newResult = new("""{"id":2}"""u8.ToArray(), "Public", protectedKeyId: null);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private string? _database;

    [Fact]
    public async Task ASecondTransactionWithTheKey_IsInProgress()
    {
        var claimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IdempotencyClaim? first = null;
        IdempotencyClaim? second = null;
        try
        {
            var one = HandleAsync(async scope =>
            {
                first = await ClaimAsync(scope, s_hash).ConfigureAwait(true);
                claimed.TrySetResult();
                await release.Task.WaitAsync(_ct).ConfigureAwait(true);
            });
            await (await Task.WhenAny(claimed.Task, one).ConfigureAwait(true)).ConfigureAwait(true);

            (await HandleAsync(async scope => second = await ClaimAsync(scope, s_hash).ConfigureAwait(true)).ConfigureAwait(true))
                .ShouldSucceed();
            release.SetResult();
            (await one.ConfigureAwait(true)).ShouldSucceed();
        }
        finally
        {
            release.TrySetResult();
        }

        first.Should().BeSameAs(IdempotencyClaim.None);
        second.Should().BeSameAs(IdempotencyClaim.InProgress);
    }

    [Fact]
    public async Task AfterTheFirstCommits_TheSecondReplays()
    {
        (await HandleAsync(ClaimAndStoreAsync)).ShouldSucceed();
        IdempotencyClaim? second = null;

        (await HandleAsync(async scope => second = await ClaimAsync(scope, s_hash).ConfigureAwait(true))).ShouldSucceed();

        second!.Stored.Should().NotBeNull();
        second.Stored!.Value!.Value.ToArray().Should().Equal(s_result.Value!.Value.ToArray());
        second.Stored.Classification.Should().Be("Public");
        second.Stored.ProtectedKeyId.Should().BeNull();
    }

    [Fact]
    public async Task AfterTheFirstRollsBack_TheSecondRunsAgain()
    {
        var first = await HandleAsync(
            async scope =>
            {
                await ClaimAndStoreAsync(scope).ConfigureAwait(true);

                // Written to the database before the refusal, so it is the transaction that takes the row back.
                await scope.Get<CourseContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
            },
            refuse: true);
        IdempotencyClaim? second = null;

        (await HandleAsync(async scope => second = await ClaimAsync(scope, s_hash).ConfigureAwait(true))).ShouldSucceed();

        first.ShouldFailWith(CourseErrors.Refused);
        second.Should().BeSameAs(IdempotencyClaim.None);
    }

    [Fact]
    public async Task ClaimAsync_AfterARolledBackUnitOfWorkInTheSameScope_FindsNone()
    {
        StoredIdempotencyResult result = new("""{"id":2}"""u8.ToArray(), "Public", protectedKeyId: null);
        using var scope = await OpenAsync();
        var first = await ExecuteAsync(
            scope,
            async () =>
            {
                await ClaimAndStoreAsync(scope).ConfigureAwait(true);

                // Saved before the refusal, so the context still tracks the row as one the database holds.
                await scope.Get<CourseContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
            },
            refuse: true);
        IdempotencyClaim? second = null;

        (await ExecuteAsync(scope, async () =>
        {
            second = await ClaimAsync(scope, s_hash).ConfigureAwait(true);
            await scope.Get<IIdempotencyStore>().StoreAsync(_tenant, Key, Request, s_hash, result, _ct).ConfigureAwait(true);
        })).ShouldSucceed();

        first.ShouldFailWith(CourseErrors.Refused);
        second.Should().BeSameAs(IdempotencyClaim.None);
        var rows = new List<IdempotencyRow>();
        (await HandleAsync(async reader => rows.AddRange(
            await reader.Get<CourseContext>().IdempotencyKeys.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true)))).ShouldSucceed();
        rows.Should().ContainSingle().Which.Result!.Value.ToArray().Should().Equal(result.Value!.Value.ToArray());
    }

    [Fact]
    public async Task AnotherHash_IsReused()
    {
        (await HandleAsync(ClaimAndStoreAsync)).ShouldSucceed();
        IdempotencyClaim? second = null;

        (await HandleAsync(async scope => second = await ClaimAsync(scope, [9, 9, 9]).ConfigureAwait(true))).ShouldSucceed();

        second.Should().BeSameAs(IdempotencyClaim.Reused);
    }

    [Fact]
    public async Task ClaimAsync_ExpiredRow_IsNone()
    {
        await StoreExpiredRowAsync();
        IdempotencyClaim? claim = null;

        (await HandleAsync(async scope => claim = await ClaimAsync(scope, s_hash).ConfigureAwait(true))).ShouldSucceed();

        claim.Should().BeSameAs(IdempotencyClaim.None);
        (await RowsAsync()).Should().BeEmpty("the claim deletes the expired row of its key");
    }

    [Fact]
    public async Task StoreAsync_AfterAnExpiredClaim_InsertsTheNewRow()
    {
        await StoreExpiredRowAsync();
        EntityState? state = null;

        (await HandleAsync(async scope =>
        {
            await ClaimAndStoreAsync(scope, s_newResult).ConfigureAwait(true);
            state = scope.Get<CourseContext>().ChangeTracker.Entries<IdempotencyRow>().Single().State;
        })).ShouldSucceed();

        state.Should().Be(EntityState.Added);
        await ShouldHoldTheNewResultAsync();
    }

    [Fact]
    public async Task StoreAsync_LiveRow_Throws()
    {
        (await HandleAsync(ClaimAndStoreAsync)).ShouldSucceed();

        var act = () => HandleAsync(async scope =>
        {
            (await ClaimAsync(scope, s_hash).ConfigureAwait(true)).Stored.Should().NotBeNull();
            await StoreAsync(scope, s_newResult).ConfigureAwait(true);
        });

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{Request}*only after a claim found none*");
    }

    [Fact]
    public async Task ClaimAsync_ExpiredRowPurgedBeforeTheCommit_StoresTheNewResult()
    {
        await StoreExpiredRowAsync();
        Task<Result>? purge = null;

        var command = await HandleAsync(async scope =>
        {
            (await ClaimAsync(scope, s_hash).ConfigureAwait(true)).Should().BeSameAs(IdempotencyClaim.None);

            // The purge has either committed or waits for this transaction, which deleted the row first.
            purge = PurgeAsync();
            await Eventually.Async(
                async () => (purge.IsCompleted || await BlocksAnotherAsync(scope).ConfigureAwait(true)).Should().BeTrue(),
                TimeSpan.FromSeconds(30),
                _ct).ConfigureAwait(true);
            await StoreAsync(scope, s_newResult).ConfigureAwait(true);
        });

        command.ShouldSucceed();
        (await purge!.ConfigureAwait(true)).ShouldSucceed();
        await ShouldHoldTheNewResultAsync();
    }

    [Fact]
    public async Task TheLock_IsTheTwoKeyFormWithItsOwnClassId()
    {
        List<int>? locks = null;

        (await HandleAsync(async scope =>
        {
            await ClaimAsync(scope, s_hash).ConfigureAwait(true);

            // The two-key form shows its keys as classid and objid, with objsubid 2 (PostgreSQL, "pg_locks").
            locks = await scope.Get<CourseContext>().Database.SqlQuery<int>(
                $"""
                SELECT CASE WHEN classid = CAST({LockClass} AS oid) AND objsubid = 2
                    AND objid = CAST(hashtext(CAST({_tenant.Value} AS text) || '/' || {Key}) AS oid) THEN 1 ELSE 0 END AS "Value"
                FROM pg_locks WHERE locktype = 'advisory' AND pid = pg_backend_pid()
                """).ToListAsync(_ct).ConfigureAwait(true);
        })).ShouldSucceed();

        locks.Should().Equal(1);
    }

    private Task<IdempotencyClaim> ClaimAsync(Scope scope, byte[] hash)
        => scope.Get<IIdempotencyStore>().ClaimAsync(_tenant, Key, Request, hash, _ct).AsTask();

    private Task ClaimAndStoreAsync(Scope scope) => ClaimAndStoreAsync(scope, s_result);

    private async Task ClaimAndStoreAsync(Scope scope, StoredIdempotencyResult result)
    {
        (await ClaimAsync(scope, s_hash).ConfigureAwait(true)).Should().BeSameAs(IdempotencyClaim.None);
        await StoreAsync(scope, result).ConfigureAwait(true);
    }

    private Task StoreAsync(Scope scope, StoredIdempotencyResult result)
        => scope.Get<IIdempotencyStore>().StoreAsync(_tenant, Key, Request, s_hash, result, _ct).AsTask();

    // Commits a row of the key and moves the clock past its expiry.
    private async Task StoreExpiredRowAsync()
    {
        (await HandleAsync(ClaimAndStoreAsync).ConfigureAwait(true)).ShouldSucceed();
        _clock.Advance(new IdempotencyOptions().Retention);
    }

    // The committed rows of the tenant.
    private async Task<List<IdempotencyRow>> RowsAsync()
    {
        using var scope = await OpenAsync().ConfigureAwait(true);
        return await scope.Get<CourseContext>().IdempotencyKeys.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true);
    }

    private async Task ShouldHoldTheNewResultAsync()
    {
        var row = (await RowsAsync().ConfigureAwait(true)).Should().ContainSingle().Subject;
        row.Result!.Value.ToArray().Should().Equal(s_newResult.Value!.Value.ToArray());
        row.CreatedAt.Should().Be(_clock.Now);
    }

    // Runs the purge as a cron execution does: as its system principal, without a tenant, in a unit of work of its own.
    private async Task<Result> PurgeAsync()
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem($"cron:{IdempotencyPurgeJob.Name}", _tenant).WithoutTenant())
            .ConfigureAwait(true);
        var job = new IdempotencyPurgeJob(scope.Get<CourseContext>(), scope.Get<ITenantElevation>(), _clock.TimeProvider);
        return await scope.Get<IUnitOfWork>().ExecuteAsync(token => job.ExecuteAsync(null!, token), _ct).ConfigureAwait(true);
    }

    // Whether another session waits for the transaction of the scope.
    private Task<bool> BlocksAnotherAsync(Scope scope)
        => scope.Get<CourseContext>().Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (SELECT 1 FROM pg_locks WHERE NOT granted AND pg_backend_pid() = ANY(pg_blocking_pids(pid))) AS "Value"
            """).SingleAsync(_ct);

    // Runs the work in a unit of work of a new scope of the tenant, which commits, or rolls back when the work is refused.
    private async Task<Result> HandleAsync(Func<Scope, Task> work, bool refuse = false)
    {
        using var scope = await OpenAsync().ConfigureAwait(true);
        return await ExecuteAsync(scope, () => work(scope), refuse).ConfigureAwait(true);
    }

    // Runs the work in a unit of work of the scope, which commits, or rolls back when the work is refused.
    private Task<Result> ExecuteAsync(Scope scope, Func<Task> work, bool refuse = false)
        => scope.Get<IUnitOfWork>().ExecuteAsync(
            async _ =>
            {
                await work().ConfigureAwait(true);
                return refuse ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success();
            },
            _ct).AsTask();

    // A scope of a host with the course context and AddYafIdempotency on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext? context = null)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"idempotency_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", _database)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(context ?? FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        return new Scope(builder.Services.BuildServiceProvider());
    }

    private sealed class Scope(ServiceProvider services) : IDisposable
    {
        private readonly IServiceScope _scope = services.CreateScope();

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public void Dispose()
        {
            _scope.Dispose();
            services.Dispose();
        }
    }
}
