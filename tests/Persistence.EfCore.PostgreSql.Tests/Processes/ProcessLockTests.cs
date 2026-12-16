using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Processes;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Processes;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Processes;

// The store of UseProcessState on the test model, as the runtime role (04 §9; ADR-0013; plan 0032, T51): the messages of one process are
// handled one after the other, and its state commits or rolls back with the handler's changes. The tests of two messages hold the first
// one's unit of work open until PostgreSQL reports the second one's session blocked, so no test depends on timing.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class ProcessLockTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Type = "process:tests.enrolment";
    private const string Key = "enrolment-0001";
    private const string New = """{"Step": "new"}""";
    private const string Paid = """{"Step": "paid"}""";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private string? _database;

    [Fact]
    public async Task TwoMessagesForOneProcess_AreHandledOneAfterTheOther()
    {
        await StartAsync(New);
        StoredProcess? seen = null;

        var (first, second) = await OverlapAsync(
            async scope => scope.Store.Save((await LoadAsync(scope).ConfigureAwait(true))! with { Data = Paid }),
            async scope =>
            {
                seen = await LoadAsync(scope).ConfigureAwait(true);
                scope.Store.Save(seen! with { Status = StoredProcess.Completed });
            });

        first.ShouldSucceed();
        second.ShouldSucceed();
        seen.Should().Be(new StoredProcess(Type, Key, Paid, StoredProcess.Active, 2));
        (await RowsAsync()).Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new { Data = Paid, Status = StoredProcess.Completed, Version = 3 });
    }

    [Fact]
    public async Task TwoStartMessagesAtOnce_CreateOneProcessAndTheSecondHandlesItAfterTheFirstCommits()
    {
        (StoredProcess Process, bool Created)? seen = null;

        var (first, second) = await OverlapAsync(
            async scope => scope.Store.Save((await CreateAsync(scope).ConfigureAwait(true)).Process with { Data = New }),
            async scope => seen = await CreateAsync(scope).ConfigureAwait(true));

        first.ShouldSucceed();
        second.ShouldSucceed();
        seen.Should().Be((new StoredProcess(Type, Key, New, StoredProcess.Active, 1), false));
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task StartMessageWhoseFirstWriterRolledBack_CreatesTheProcessItself()
    {
        (StoredProcess Process, bool Created)? seen = null;

        var (first, second) = await OverlapAsync(
            scope => CreateAsync(scope),
            async scope => seen = await CreateAsync(scope).ConfigureAwait(true),
            refuseFirst: true);

        first.ShouldFailWith(CourseErrors.Refused);
        second.ShouldSucceed();
        seen.Should().Be((new StoredProcess(Type, Key, "{}", StoredProcess.Active, 0), true));
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task StateCommitsWithTheHandlersChanges()
    {
        var course = CourseId.New();

        var result = await HandleAsync(Tenant(), async scope =>
        {
            scope.Store.Save((await CreateAsync(scope).ConfigureAwait(true)).Process with { Data = Paid });
            AddCourse(scope, course);
        });

        result.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            TenantId = _tenant.Value, ProcessType = Type, CorrelationKey = Key, Data = Paid, Status = StoredProcess.Active, Version = 1,
            CreatedAt = _clock.Now, UpdatedAt = _clock.Now,
        });
        (await CourseExistsAsync(course)).Should().BeTrue();
    }

    [Fact]
    public async Task RolledBackHandler_LeavesTheStateAsItWas()
    {
        await StartAsync(New);
        var course = CourseId.New();

        var result = await HandleAsync(
            Tenant(),
            async scope =>
            {
                scope.Store.Save((await LoadAsync(scope).ConfigureAwait(true))! with { Data = Paid });
                AddCourse(scope, course);

                // Written to the database before the refusal, so it is the transaction that takes both back.
                await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
            },
            refuse: true);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Data = New, Version = 1 });
        (await CourseExistsAsync(course)).Should().BeFalse();
    }

    [Fact]
    [Control("S4")]
    public async Task ProcessOfAnotherTenant_IsInvisible()
    {
        await StartAsync(New);
        StoredProcess? loaded = null;
        (StoredProcess Process, bool Created)? started = null;

        var result = await HandleAsync(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()), async scope =>
        {
            loaded = await LoadAsync(scope).ConfigureAwait(true);
            started = await CreateAsync(scope).ConfigureAwait(true);
        });

        result.ShouldSucceed();
        loaded.Should().BeNull();
        started.Should().Be((new StoredProcess(Type, Key, "{}", StoredProcess.Active, 0), true));
        (await RowsAsync()).Should().ContainSingle().Which.Data.Should().Be(New);
    }

    // The tenant filter and the policy both admit the row here, so only the statement's own tenant keeps it out.
    [Fact]
    [Control("S4")]
    public async Task ProcessOfAnAdditionalTenant_IsNotLoaded()
    {
        await StartAsync(New);
        StoredProcess? loaded = null;

        var result = await HandleAsync(
            FakeExecutionContext.ForUser(UserId.New(), TenantId.New()).WithAdditionalTenants(_tenant),
            async scope => loaded = await LoadAsync(scope).ConfigureAwait(true));

        result.ShouldSucceed();
        loaded.Should().BeNull();
    }

    [Fact]
    [Control("S4")]
    public async Task ProcessOfAnotherTenant_InsideAnElevation_IsNotLoaded()
    {
        await StartAsync(New);
        StoredProcess? loaded = null;
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("cron:tests", TenantId.New()));
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("process lock tests", _ct);
        await using var _ = elevation.ConfigureAwait(true);

        var result = await HandleAsync(scope, async elevated => loaded = await LoadAsync(elevated).ConfigureAwait(true));

        result.ShouldSucceed();
        loaded.Should().BeNull();
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    private static void AddCourse(Scope scope, CourseId id)
    {
        var course = new CourseData();
        Course.Create(id, "Domain modelling").Snapshot(course);
        scope.Context.Courses.Add(course);
    }

    private Task<StoredProcess?> LoadAsync(Scope scope) => scope.Store.LoadForUpdateAsync(Type, Key, _ct).AsTask();

    private Task<(StoredProcess Process, bool Created)> CreateAsync(Scope scope) => scope.Store.CreateForUpdateAsync(Type, Key, _ct).AsTask();

    // Handles two messages of the tenant: the second starts once the first one's work is done, and the first one's unit of work ends only
    // when the second one's session waits for it.
    private async Task<(Result First, Result Second)> OverlapAsync(Func<Scope, Task> first, Func<Scope, Task> second, bool refuseFirst = false)
    {
        var worked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var one = HandleAsync(
                Tenant(),
                async scope =>
                {
                    await first(scope).ConfigureAwait(true);
                    worked.TrySetResult();
                    await release.Task.WaitAsync(_ct).ConfigureAwait(true);
                },
                refuseFirst);
            await (await Task.WhenAny(worked.Task, one).ConfigureAwait(true)).ConfigureAwait(true);
            var two = HandleAsync(Tenant(), second);
            await Eventually.Async(
                async () => (await BlockedSessionsAsync().ConfigureAwait(true)).Should().Be(1), TimeSpan.FromSeconds(30), _ct).ConfigureAwait(true);
            two.IsCompleted.Should().BeFalse();
            release.SetResult();
            return (await one.ConfigureAwait(true), await two.ConfigureAwait(true));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    // The sessions of the test's database that wait for a lock another session holds.
    private async Task<int> BlockedSessionsAsync()
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0
            """).SingleAsync(_ct).ConfigureAwait(true);
    }

    // Starts the tenant's process and saves the data, which makes its version 1.
    private async Task StartAsync(string data)
        => (await HandleAsync(
            Tenant(),
            async scope => scope.Store.Save((await CreateAsync(scope).ConfigureAwait(true)).Process with { Data = data })).ConfigureAwait(true))
            .ShouldSucceed();

    private async Task<Result> HandleAsync(FakeExecutionContext context, Func<Scope, Task> work, bool refuse = false)
    {
        using var scope = await OpenAsync(context).ConfigureAwait(true);
        return await HandleAsync(scope, work, refuse).ConfigureAwait(true);
    }

    // Runs the work in a unit of work of the scope, which commits, or rolls back when the work is refused.
    private async Task<Result> HandleAsync(Scope scope, Func<Scope, Task> work, bool refuse = false)
        => await scope.Get<IUnitOfWork>().ExecuteAsync(
            async _ =>
            {
                await work(scope).ConfigureAwait(true);
                return refuse ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success();
            },
            _ct).ConfigureAwait(true);

    // The committed rows of the test's tenant.
    private async Task<List<ProcessStateRow>> RowsAsync()
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Set<ProcessStateRow>().AsNoTracking().ToListAsync(_ct).ConfigureAwait(true);
    }

    private async Task<bool> CourseExistsAsync(CourseId id)
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Courses.AsNoTracking().AnyAsync(data => data.Id == id.Value, _ct).ConfigureAwait(true);
    }

    private FakeExecutionContext Tenant() => FakeExecutionContext.ForUser(UserId.New(), _tenant);

    // A scope of a host with the course context, AddYafJobs and UseProcessState, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"processes_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", _database)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(context);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseProcessState<CourseContext>());
        return new Scope(builder.Services.BuildServiceProvider());
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(ServiceProvider services)
        {
            _services = services;
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
            Store = Get<IProcessStateStore>();
        }

        public CourseContext Context { get; }

        public IProcessStateStore Store { get; }

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }
}
