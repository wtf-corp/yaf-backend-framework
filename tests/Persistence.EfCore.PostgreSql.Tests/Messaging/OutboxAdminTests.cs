using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Security;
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

// The operator's port UseOutbox registers, as the runtime role (06 §3.1 "Parked rows and order", §8 outbox 6; 09 §8; plan 0027, Q5, T32): a
// released row is retried from attempt 0, a discarded one is marked and recorded as outbox.discarded; both act on the rows the caller can see.
[Trait("Category", "Docker")]
public sealed class OutboxAdminTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Type = "tests.course-opened.v1";
    private const string Reason = "superseded by a correction";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly UserId _operator = UserId.New();
    private readonly TestClock _clock = new();
    private DateTimeOffset _idTime = DateTimeOffset.UtcNow;
    private string? _database;

    [Fact]
    public async Task Release_AParkedRow_RetriesItFromAttemptZero()
    {
        var id = await SeedParkedAsync();

        using var scope = await OperatorAsync();
        var result = await scope.Get<IOutboxAdmin>().ReleaseAsync(id, _ct);

        result.ShouldSucceed();
        (await RowAsync(id)).Should().BeEquivalentTo(new { Attempts = 0, ParkedAt = (DateTimeOffset?)null, DiscardedAt = (DateTimeOffset?)null, NotBefore = _clock.Now });
        (await RelayAsync(relay => ClaimAsync(relay))).Select(claimed => claimed.Id).Should().Equal(id.Value);
    }

    [Fact]
    public async Task Release_ThenLaterRowsOfTheKey_ArePublishedInOrder()
    {
        var first = await SeedParkedAsync(key: "course-1");
        var second = await SeedAsync(key: "course-1");
        var whileParked = await RelayAsync(relay => ClaimAsync(relay));

        using (var scope = await OperatorAsync())
        {
            (await scope.Get<IOutboxAdmin>().ReleaseAsync(first, _ct)).ShouldSucceed();
        }

        var afterRelease = await RelayAsync(relay => ClaimAsync(relay));
        await RelayAsync(relay => relay.Get<IOutboxStore>().MarkPublishedAsync(first, _ct).AsTask());
        var afterPublish = await RelayAsync(relay => ClaimAsync(relay));

        whileParked.Should().BeEmpty();
        afterRelease.Select(row => row.Id).Should().Equal(first.Value);
        afterPublish.Select(row => row.Id).Should().Equal(second.Value);
    }

    [Fact]
    public async Task Discard_MarksTheRowAndRecordsOutboxDiscardedWithActorAndReason()
    {
        var id = await SeedParkedAsync();

        using var scope = await OperatorAsync();
        var result = await scope.Get<IOutboxAdmin>().DiscardAsync(id, Reason, _ct);

        result.ShouldSucceed();
        (await RowAsync(id)).Should().Match<OutboxRow>(row => row.DiscardedAt == _clock.Now && row.PublishedAt == null && row.ParkedAt != null);
        var recorded = scope.Events.Should().ContainSingle().Subject;
        recorded.Should().BeEquivalentTo(new
        {
            Type = SecurityEventTypes.OutboxDiscarded,
            Severity = SecurityEventSeverity.Warning,
            Outcome = SecurityEventOutcome.Success,
            Tenant = (TenantId?)_tenant,
            Resource = Type,
            Reason,
            Data = (object)id,
        });
        recorded.Actor!.UserId.Should().Be(_operator);
    }

    [Fact]
    public async Task Discard_UnblocksTheKey()
    {
        var discarded = await SeedParkedAsync(key: "course-1");
        var later = await SeedAsync(key: "course-1");

        using (var scope = await OperatorAsync())
        {
            (await scope.Get<IOutboxAdmin>().DiscardAsync(discarded, Reason, _ct)).ShouldSucceed();
        }

        var claimed = await RelayAsync(relay => ClaimAsync(relay));

        claimed.Select(row => row.Id).Should().Equal(later.Value);
    }

    [Fact]
    public async Task Release_ARowThatIsNotParked_IsCoreOutboxNotParked()
    {
        var open = await SeedAsync();
        var discarded = await SeedParkedAsync();
        using var scope = await OperatorAsync();
        (await scope.Get<IOutboxAdmin>().DiscardAsync(discarded, Reason, _ct)).ShouldSucceed();

        var releaseOpen = await scope.Get<IOutboxAdmin>().ReleaseAsync(open, _ct);
        var discardOpen = await scope.Get<IOutboxAdmin>().DiscardAsync(open, Reason, _ct);
        var releaseDiscarded = await scope.Get<IOutboxAdmin>().ReleaseAsync(discarded, _ct);
        var discardAgain = await scope.Get<IOutboxAdmin>().DiscardAsync(discarded, Reason, _ct);

        foreach (var result in new[] { releaseOpen, discardOpen, releaseDiscarded, discardAgain })
        {
            result.ShouldFailWith(OutboxErrors.NotParked);
        }

        (await RowAsync(open)).Should().BeEquivalentTo(new { ParkedAt = (DateTimeOffset?)null, DiscardedAt = (DateTimeOffset?)null });
        (await RowAsync(discarded)).ParkedAt.Should().NotBeNull();
        scope.Events.Should().ContainSingle();
    }

    [Fact]
    public async Task UnknownId_IsCoreOutboxNotFound()
    {
        await SeedParkedAsync();
        using var scope = await OperatorAsync();

        var release = await scope.Get<IOutboxAdmin>().ReleaseAsync(MessageId.New(), _ct);
        var discard = await scope.Get<IOutboxAdmin>().DiscardAsync(MessageId.New(), Reason, _ct);

        release.ShouldFailWith(OutboxErrors.NotFound);
        discard.ShouldFailWith(OutboxErrors.NotFound);
        scope.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task RowOfAnotherTenant_IsNotFound()
    {
        var other = TenantId.New();
        var id = await SeedParkedAsync(tenant: other);
        using var scope = await OperatorAsync();

        var release = await scope.Get<IOutboxAdmin>().ReleaseAsync(id, _ct);
        var discard = await scope.Get<IOutboxAdmin>().DiscardAsync(id, Reason, _ct);

        release.ShouldFailWith(OutboxErrors.NotFound);
        discard.ShouldFailWith(OutboxErrors.NotFound);
        (await RowAsync(id, other)).Should().Match<OutboxRow>(row => row.Attempts == 20 && row.ParkedAt != null && row.DiscardedAt == null);
        scope.Events.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Discard_BlankReason_Throws(string? reason)
    {
        var id = await SeedParkedAsync();
        using var scope = await OperatorAsync();

        var discard = () => scope.Get<IOutboxAdmin>().DiscardAsync(id, reason!, _ct).AsTask();

        await discard.Should().ThrowAsync<ArgumentException>();
        (await RowAsync(id)).DiscardedAt.Should().BeNull();
        scope.Events.Should().BeEmpty();
    }

    private Task<IReadOnlyList<OutboxRow>> ClaimAsync(Scope scope)
        => scope.Get<IOutboxClaims>().ClaimAsync(new OutboxClaim("relay-1", 10, TimeSpan.FromMinutes(1)), _ct);

    // Adds a row and parks it at the attempt limit, as the relay does.
    private async Task<MessageId> SeedParkedAsync(string? key = null, TenantId? tenant = null)
    {
        var id = await SeedAsync(key, tenant).ConfigureAwait(true);
        await RelayAsync(scope => scope.Get<IOutboxStore>()
            .RecordFailureAsync(id, 20, _clock.Now.AddMinutes(5), "TimeoutException", park: true, _ct).AsTask()).ConfigureAwait(true);
        return id;
    }

    // Adds one row in a unit of work of its tenant; the ids grow with each row. Returns the row's id.
    private async Task<MessageId> SeedAsync(string? key = null, TenantId? tenant = null)
    {
        var owner = tenant ?? _tenant;
        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), owner)).ConfigureAwait(true);
        _idTime = _idTime.AddMilliseconds(1);
        var message = new OutboxMessage(MessageId.From(Guid.CreateVersion7(_idTime)), owner, Type, "{}", _clock.Now)
        {
            PartitionKey = key,
            NotBefore = _clock.Now,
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

    // A scope of the operator, a user of the test's tenant.
    private Task<Scope> OperatorAsync() => OpenAsync(FakeExecutionContext.ForUser(_operator, _tenant));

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

    // The row as its tenant sees it.
    private async Task<OutboxRow> RowAsync(MessageId id, TenantId? tenant = null)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), tenant ?? _tenant)).ConfigureAwait(true);
        return await scope.Context.Outbox.AsNoTracking().SingleAsync(row => row.Id == id.Value, _ct).ConfigureAwait(true);
    }

    // A scope of a host with the course context and UseOutbox, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"admin_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        return new Scope(_database, context, _clock);
    }

    // Also the scope's security event recorder, which keeps what is recorded.
    private sealed class Scope : IDisposable, ISecurityEventRecorder
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;
        private readonly List<SecurityEvent> _events = [];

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
            builder.Services.AddSingleton<ISecurityEventRecorder>(this);
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            builder.AddYafMessaging(messaging => messaging.UseOutbox<CourseContext>().PublishEventsFrom(typeof(CourseOpenedV1).Assembly));
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Add(securityEvent);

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
