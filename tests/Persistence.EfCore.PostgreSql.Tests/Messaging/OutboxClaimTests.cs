using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The claim AddYafPostgres registers for an outbox context, as the runtime role (06 §3.1 step 1, "Parked rows and order", §8 outbox 3, 4, 6;
// research §3; plan 0027, T30): due rows under FOR UPDATE SKIP LOCKED, at most the first open row of each partition key, in id order.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class OutboxClaimTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Type = "tests.course-opened.v1";
    private const string OtherType = "tests.course-closed.v1";
    private static readonly TimeSpan s_duration = TimeSpan.FromMinutes(1);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private DateTimeOffset _idTime = DateTimeOffset.UtcNow;
    private string? _database;

    [Fact]
    public async Task TwoClaims_AtOnce_NeverReturnTheSameRow()
    {
        for (var i = 0; i < 40; i++)
        {
            await SeedAsync();
        }

        var claims = await Task.WhenAll(Enumerable.Range(1, 4).Select(relay => RelayAsync(scope => ClaimAsync(scope, $"relay-{relay}", 10))));

        var ids = claims.SelectMany(rows => rows).Select(row => row.Id).ToList();
        ids.Should().OnlyHaveUniqueItems().And.HaveCount(40);
        (await RowsAsync()).Should().OnlyContain(row => row.ClaimedBy != null && row.ClaimedUntil == _clock.Now + s_duration);
    }

    [Fact]
    public async Task Claim_TakesOnlyDueUnpublishedRows()
    {
        var due = await SeedAsync();
        await SeedAsync(notBefore: _clock.Now.AddSeconds(1));
        var published = await SeedAsync();
        await RelayAsync(scope => scope.Get<IOutboxStore>().MarkPublishedAsync(published, _ct).AsTask());

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(due.Value);
        claimed.Single().Should().BeEquivalentTo(new { ClaimedBy = "relay-1", ClaimedUntil = (DateTimeOffset?)(_clock.Now + s_duration) });
    }

    [Fact]
    public async Task ExpiredClaim_IsTakenAgain()
    {
        var id = await SeedAsync();
        await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        var whileHeld = await RelayAsync(scope => ClaimAsync(scope, "relay-2"));
        _clock.Advance(s_duration + TimeSpan.FromSeconds(1));
        var afterExpiry = await RelayAsync(scope => ClaimAsync(scope, "relay-2"));

        whileHeld.Should().BeEmpty();
        afterExpiry.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = id.Value, ClaimedBy = "relay-2" });
    }

    [Fact]
    public async Task Claim_ReturnsOnlyTheFirstOpenRowOfAKey()
    {
        var first = await SeedAsync(key: "course-1");
        await SeedAsync(key: "course-1");
        var other = await SeedAsync(key: "course-2");
        await SeedAsync(key: "course-2");

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(first.Value, other.Value);
    }

    // A key orders the rows of one tenant (06 §3.1; plan 0029, deviation 1): a tenant's open row does not hold back another's.
    [Fact]
    public async Task Claim_OfAKeyTwoTenantsShare_TakesTheFirstRowOfEach()
    {
        var own = await SeedAsync(key: "course-1");
        var other = await SeedAsync(key: "course-1", tenant: TenantId.New());

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(own.Value, other.Value);
    }

    [Fact]
    public async Task ParkedRow_DoesNotBlockAnotherTenant()
    {
        var parked = await SeedAsync(key: "course-1");
        await SeedAsync(key: "course-1");
        var other = await SeedAsync(key: "course-1", tenant: TenantId.New());
        await ParkAsync(parked);

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(other.Value);
    }

    [Fact]
    public async Task TwoRelays_KeepTheOrderOfAKey()
    {
        var first = await SeedAsync(key: "course-1");
        var second = await SeedAsync(key: "course-1");

        // A transaction of another relay that has locked the first row and not committed: the row is skipped, and still blocks its key.
        var whileLocked = await RelayAsync(holder => InTransactionAsync(holder, async token =>
        {
            await holder.Context.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM yaf_outbox WHERE id = {first.Value} FOR UPDATE")
                .ToListAsync(token).ConfigureAwait(true);
            return await RelayAsync(scope => ClaimAsync(scope, "relay-2")).ConfigureAwait(true);
        }));
        var byRelay1 = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));
        var byRelay2 = await RelayAsync(scope => ClaimAsync(scope, "relay-2"));
        await RelayAsync(scope => scope.Get<IOutboxStore>().MarkPublishedAsync(first, _ct).AsTask());
        var afterPublish = await RelayAsync(scope => ClaimAsync(scope, "relay-2"));

        whileLocked.Should().BeEmpty();
        byRelay1.Select(row => row.Id).Should().Equal(first.Value);
        byRelay2.Should().BeEmpty();
        afterPublish.Select(row => row.Id).Should().Equal(second.Value);
    }

    [Fact]
    public async Task ParkedRow_BlocksLaterRowsOfItsKey()
    {
        var parked = await SeedAsync(key: "course-1");
        await SeedAsync(key: "course-1");
        await ParkAsync(parked);

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Should().BeEmpty();
    }

    [Fact]
    public async Task ParkedRow_OfASkipAndContinueType_DoesNot()
    {
        var parked = await SeedAsync(key: "course-1", type: OtherType);
        var later = await SeedAsync(key: "course-1");
        await ParkAsync(parked);

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1", skipAndContinue: [OtherType]));
        var otherTypes = await RelayAsync(scope => ClaimAsync(scope, "relay-2", skipAndContinue: [Type]));

        claimed.Select(row => row.Id).Should().Equal(later.Value);
        otherTypes.Should().BeEmpty();
    }

    [Fact]
    public async Task DiscardedRow_DoesNotBlock()
    {
        var discarded = await SeedAsync(key: "course-1");
        var later = await SeedAsync(key: "course-1");
        await ParkAsync(discarded);
        await RelayAsync(scope => UpdateAsync(scope, discarded, row => row.SetProperty(r => r.DiscardedAt, _clock.Now)));

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(later.Value);
    }

    [Fact]
    public async Task RowsWithoutAKey_NeverBlock()
    {
        var parked = await SeedAsync();
        var first = await SeedAsync();
        var second = await SeedAsync();
        await ParkAsync(parked);

        var byRelay1 = await RelayAsync(scope => ClaimAsync(scope, "relay-1", batchSize: 1));
        var byRelay2 = await RelayAsync(scope => ClaimAsync(scope, "relay-2"));

        byRelay1.Select(row => row.Id).Should().Equal(first.Value);
        byRelay2.Select(row => row.Id).Should().Equal(second.Value);
    }

    [Fact]
    public async Task Claim_ReadsRowsOfEveryTenantUnderTheElevation()
    {
        var own = await SeedAsync();
        var other = await SeedAsync(tenant: TenantId.New());

        var claimed = await RelayAsync(scope => ClaimAsync(scope, "relay-1"));

        claimed.Select(row => row.Id).Should().Equal(own.Value, other.Value);
    }

    [Fact]
    public async Task Claim_WithoutElevation_ReadsNone()
    {
        await SeedAsync();

        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("outbox-relay", TenantId.New()).WithoutTenant());
        var claimed = await ClaimAsync(scope, "relay-1");

        claimed.Should().BeEmpty();
        (await RowsAsync()).Should().ContainSingle().Which.ClaimedBy.Should().BeNull();
    }

    private Task<IReadOnlyList<OutboxRow>> ClaimAsync(Scope scope, string holder, int batchSize = 10, string[]? skipAndContinue = null)
        => scope.Get<IOutboxClaims>().ClaimAsync(
            new OutboxClaim(holder, batchSize, s_duration) { SkipAndContinueTypes = new HashSet<string>(skipAndContinue ?? []) }, _ct);

    private Task<bool> ParkAsync(MessageId id)
        => RelayAsync(scope => scope.Get<IOutboxStore>().RecordFailureAsync(id, 20, _clock.Now, "TimeoutException", park: true, _ct).AsTask());

    // One update of a row in a transaction of its own, as the relay's writes are.
    private Task<int> UpdateAsync(Scope scope, MessageId id, Action<UpdateSettersBuilder<OutboxRow>> set)
        => InTransactionAsync(scope, token => scope.Context.Outbox.Where(row => row.Id == id.Value).ExecuteUpdateAsync(set, token));

    // Runs the work in a transaction of the scope's context, inside its execution strategy, and commits it after the work.
    private Task<T> InTransactionAsync<T>(Scope scope, Func<CancellationToken, Task<T>> work)
        => scope.Context.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await scope.Context.Database.BeginTransactionAsync(token).ConfigureAwait(true);
                await using (transaction.ConfigureAwait(true))
                {
                    var result = await work(token).ConfigureAwait(true);
                    await transaction.CommitAsync(token).ConfigureAwait(true);
                    return result;
                }
            },
            _ct);

    // Adds one row in a unit of work of its tenant; the ids grow with each row, as T16 creates them. Returns the row's id.
    private async Task<MessageId> SeedAsync(string? key = null, string type = Type, DateTimeOffset? notBefore = null, TenantId? tenant = null)
    {
        var owner = tenant ?? _tenant;
        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), owner)).ConfigureAwait(true);
        _idTime = _idTime.AddMilliseconds(1);
        var message = new OutboxMessage(MessageId.From(Guid.CreateVersion7(_idTime)), owner, type, "{}", _clock.Now)
        {
            PartitionKey = key,
            NotBefore = notBefore ?? _clock.Now,
        };
        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                scope.Get<IOutboxStore>().Add(message);
                return ValueTask.FromResult(Result.Success());
            },
            _ct).ConfigureAwait(true);
        result.ShouldSucceed();
        return message.Id;
    }

    // Runs the relay's work in a scope of the system principal under the standing elevation, as the relay does.
    private async Task<T> RelayAsync<T>(Func<Scope, Task<T>> work)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("outbox-relay", TenantId.New()).WithoutTenant()).ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("outbox-relay", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope).ConfigureAwait(true);
        }
    }

    private Task<bool> RelayAsync(Func<Scope, Task> work) => RelayAsync(async scope =>
    {
        await work(scope).ConfigureAwait(true);
        return true;
    });

    // The rows the test's tenant sees, in the order of their ids.
    private async Task<List<OutboxRow>> RowsAsync()
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), _tenant)).ConfigureAwait(true);
        return await scope.Context.Outbox.AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct).ConfigureAwait(true);
    }

    // A scope of a host with the course context and UseOutbox, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"claim_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        return new Scope(_database, context, _clock);
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(string connectionString, FakeExecutionContext context, TestClock clock)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([
                KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString),
                KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
                KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
                KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            ]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            builder.Services.AddSingleton(clock.TimeProvider);
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            builder.AddYafMessaging(messaging => messaging.UseOutbox<CourseContext>().PublishEventsFrom(typeof(CourseOpenedV1).Assembly));
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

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
