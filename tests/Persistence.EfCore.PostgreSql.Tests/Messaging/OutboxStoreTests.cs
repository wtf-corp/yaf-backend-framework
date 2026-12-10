using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Messaging;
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

// The store of UseOutbox on the test model, as the runtime role (06 §3, §3.1 steps 3–4; 04 §11; plan 0027, T29): a published row commits
// with the unit of work's change, once also when the unit of work is retried; the relay's writes run under its standing elevation.
[Trait("Category", "Docker")]
public sealed class OutboxStoreTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Relay = "relay-1";
    private static readonly OutboxClaim s_claim = new(Relay, 10, TimeSpan.FromMinutes(1));

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private string? _database;

    [Fact]
    public async Task Add_InAUnitOfWork_CommitsTheRowWithTheChange()
    {
        using var scope = await OpenAsync(Tenant());
        var course = CourseId.New();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                AddCourse(scope, course);
                scope.Get<IIntegrationEventPublisher>().Publish(new CourseOpenedV1("Domain modelling"), new PublishOptions("course-1"));
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        (await RelayAsync(relay => relay.Context.Courses.AsNoTracking().AnyAsync(data => data.Id == course.Value, _ct))).Should().BeTrue();
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            TenantId = _tenant.Value, Type = "tests.course-opened.v1", PartitionKey = "course-1", CreatedAt = _clock.Now, NotBefore = _clock.Now,
            Attempts = 0, PublishedAt = (DateTimeOffset?)null,
        });
    }

    [Fact]
    public async Task Add_OutsideAUnitOfWork_Throws()
    {
        using var scope = await OpenAsync(Tenant());
        var store = scope.Get<IOutboxStore>();

        var add = () => store.Add(Message());

        add.Should().Throw<InvalidOperationException>();
        scope.Context.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task RolledBackUnitOfWork_LeavesNoRow()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                scope.Get<IOutboxStore>().Add(Message());
                return ValueTask.FromResult(Result.Failure(CourseErrors.Refused.ToError()));
            },
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task RetriedUnitOfWork_WritesOneRow()
    {
        using var scope = await OpenAsync(Tenant());
        var attempts = 0;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                scope.Get<IOutboxStore>().Add(Message());
                await scope.Context.SaveChangesAsync(token).ConfigureAwait(true);
                return ++attempts == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : Result.Success();
            },
            _ct);

        result.ShouldSucceed();
        attempts.Should().Be(2);
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task MarkPublished_SetsPublishedAtAndClearsTheClaim()
    {
        var id = await SeedAsync();

        await RelayAsync(async relay =>
        {
            await relay.Store.ClaimAsync(s_claim, _ct).ConfigureAwait(true);
            await relay.Store.MarkPublishedAsync(id, _ct).ConfigureAwait(true);
        });

        (await RowsAsync()).Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new { PublishedAt = (DateTimeOffset?)_clock.Now, ClaimedBy = (string?)null, ClaimedUntil = (DateTimeOffset?)null });
    }

    [Fact]
    public async Task RecordFailure_SetsAttemptsNotBeforeAndLastError()
    {
        var id = await SeedAsync();
        var notBefore = _clock.Now.AddSeconds(30);

        await RelayAsync(async relay =>
        {
            await relay.Store.ClaimAsync(s_claim, _ct).ConfigureAwait(true);
            await relay.Store.RecordFailureAsync(id, 3, notBefore, "TimeoutException: no confirm", park: false, _ct).ConfigureAwait(true);
        });

        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Attempts = 3, NotBefore = notBefore, LastError = "TimeoutException: no confirm", ParkedAt = (DateTimeOffset?)null,
            ClaimedBy = (string?)null, ClaimedUntil = (DateTimeOffset?)null, PublishedAt = (DateTimeOffset?)null,
        });
    }

    [Fact]
    public async Task RecordFailure_WithPark_SetsParkedAt()
    {
        var id = await SeedAsync();

        await RelayAsync(relay => relay.Store.RecordFailureAsync(id, 20, _clock.Now, "TimeoutException: no confirm", park: true, _ct).AsTask());

        (await RowsAsync()).Should().ContainSingle().Which.ParkedAt.Should().Be(_clock.Now);
    }

    [Fact]
    public async Task ReleaseClaims_FreesOnlyTheHoldersRows()
    {
        await SeedAsync();
        await SeedAsync();

        await RelayAsync(async relay =>
        {
            await relay.Store.ClaimAsync(new OutboxClaim(Relay, 1, TimeSpan.FromMinutes(1)), _ct).ConfigureAwait(true);
            await relay.Store.ClaimAsync(new OutboxClaim("relay-2", 1, TimeSpan.FromMinutes(1)), _ct).ConfigureAwait(true);
            await relay.Store.ReleaseClaimsAsync(Relay, _ct).ConfigureAwait(true);
        });

        (await RowsAsync()).Select(row => row.ClaimedBy).Should().BeEquivalentTo([null, "relay-2"]);
    }

    [Fact]
    public async Task Measure_CountsPendingParkedAndTheOldest()
    {
        var published = await SeedAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        var parked = await SeedAsync();
        _clock.Advance(TimeSpan.FromMinutes(1));
        await SeedAsync();

        var backlog = await RelayAsync(async relay =>
        {
            await relay.Store.MarkPublishedAsync(published, _ct).ConfigureAwait(true);
            await relay.Store.RecordFailureAsync(parked, 20, _clock.Now, "TimeoutException: no confirm", park: true, _ct).ConfigureAwait(true);
            return await relay.Store.MeasureAsync(_ct).ConfigureAwait(true);
        });

        (backlog.Pending, backlog.Parked, backlog.OldestUnpublishedAt).Should().Be((2, 1, (DateTimeOffset?)_clock.Now.AddMinutes(-1)));
    }

    [Fact]
    public async Task Store_ClearsTheChangeTrackerPerBatch()
    {
        var id = await SeedAsync();

        var (claimed, tracked) = await RelayAsync(async relay =>
            (await relay.Store.ClaimAsync(s_claim, _ct).ConfigureAwait(true), relay.Context.ChangeTracker.Entries().Count()));

        claimed.Should().ContainSingle().Which.Id.Should().Be(id);
        tracked.Should().Be(0);
    }

    private static void AddCourse(Scope scope, CourseId id)
    {
        var course = new CourseData();
        Course.Create(id, "Domain modelling").Snapshot(course);
        scope.Context.Courses.Add(course);
    }

    private OutboxMessage Message() => new(MessageId.From(Guid.CreateVersion7()), _tenant, "tests.course-opened.v1", "{}", _clock.Now);

    // Adds one row in a unit of work of the tenant; returns its id.
    private async Task<MessageId> SeedAsync()
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        var message = Message();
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
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Outbox.AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct).ConfigureAwait(true);
    }

    private FakeExecutionContext Tenant() => FakeExecutionContext.ForUser(UserId.New(), _tenant);

    // A scope of a host with the course context and UseOutbox, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"outbox_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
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
            builder.Services.AddScoped<IOutboxClaims>(provider =>
                new FakeOutboxClaims(provider.GetRequiredService<CourseContext>(), clock.TimeProvider));
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            builder.AddYafMessaging(messaging => messaging.UseOutbox<CourseContext>().PublishEventsFrom(typeof(CourseOpenedV1).Assembly));
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public IOutboxStore Store => Get<IOutboxStore>();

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
