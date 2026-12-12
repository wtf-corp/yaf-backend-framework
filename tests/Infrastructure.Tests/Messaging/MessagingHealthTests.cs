using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 12 §6 (readiness degraded by a parked or lagging outbox, failed without the transport; startup waits for the topology; 2 s per check; no
// detail outside Development); 06 §6 (TopologyMode), §3.1 step 4; plan 0027, T24. The outbox check reads what the relay last measured, so the
// tests let the relay measure once more by moving the clock past its poll interval. Time is the test's clock; nothing sleeps.
public sealed class MessagingHealthTests : IDisposable
{
    private const string TransportCheck = "yaf.messaging.transport";
    private const string TopologyCheck = "yaf.messaging.topology";
    private const string OutboxCheck = "yaf.messaging.outbox";

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly BacklogStore _store = new();
    private readonly HealthTransport _transport = new();
    private IHost? _host;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task ParkedRow_DegradesReadiness()
    {
        _store.Backlog = new OutboxBacklog(1, 1, _clock.Now);
        await StartAsync().ConfigureAwait(true);

        await MeasuredAsync().ConfigureAwait(true);

        (await EntryAsync(OutboxCheck).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Degraded);
    }

    [Fact]
    public async Task LagAboveThreshold_Degrades()
    {
        _store.Backlog = new OutboxBacklog(1, 0, _clock.Now - TimeSpan.FromMinutes(2));
        await StartAsync().ConfigureAwait(true);

        await MeasuredAsync().ConfigureAwait(true);

        (await EntryAsync(OutboxCheck).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Degraded);
    }

    // Readiness is healthy again once the relay measures a backlog without a parked row, as after the row is discarded (OutboxBacklog).
    [Fact]
    public async Task BacklogWithoutAParkedRow_IsHealthyAgain()
    {
        _store.Backlog = new OutboxBacklog(1, 1, _clock.Now);
        await StartAsync().ConfigureAwait(true);
        await MeasuredAsync().ConfigureAwait(true);
        var parked = await EntryAsync(OutboxCheck).ConfigureAwait(true);

        _store.Backlog = new OutboxBacklog(0, 0, null);
        await MeasuredAsync().ConfigureAwait(true);
        await MeasuredAsync().ConfigureAwait(true);

        (parked.Status, (await EntryAsync(OutboxCheck).ConfigureAwait(true)).Status).Should().Be((HealthStatus.Degraded, HealthStatus.Healthy));
    }

    [Fact]
    public async Task TransportDown_FailsReadiness()
    {
        await StartAsync().ConfigureAwait(true);
        var up = await EntryAsync(TransportCheck).ConfigureAwait(true);

        _transport.Health = HealthCheckResult.Unhealthy("The broker refused the connection.");
        var down = await EntryAsync(TransportCheck).ConfigureAwait(true);
        _transport.Failure = new TimeoutException("No answer from the broker.");
        var throwing = await EntryAsync(TransportCheck).ConfigureAwait(true);

        (up.Status, down.Status, throwing.Status).Should().Be((HealthStatus.Healthy, HealthStatus.Unhealthy, HealthStatus.Unhealthy));
    }

    [Fact]
    public async Task Validate_WithAMissingQueue_FailsTheStartNamingIt()
    {
        _transport.Missing = ["conference.registrations"];

        var start = () => StartAsync(topology: "Validate");

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(true))
            .Which.Message.Should().Contain("conference.registrations").And.Contain("Messaging:Topology");
        _transport.Modes.Should().Equal(TopologyMode.Validate);
        var log = Logs().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.TopologyChecked).Subject;
        (log.GetStructuredStateValue("Mode"), log.GetStructuredStateValue("Missing")).Should().Be(("Validate", "conference.registrations"));
    }

    [Fact]
    public async Task Provision_CreatesAndStartupIsHealthy()
    {
        _transport.Missing = ["conference.registrations"];

        await StartAsync(topology: "Provision").ConfigureAwait(true);

        _transport.Modes.Should().Equal(TopologyMode.Provision);
        (await EntryAsync(TopologyCheck).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy);
        Logs().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.TopologyChecked);
    }

    [Fact]
    public async Task Topology_None_ChecksNothing()
    {
        _transport.Missing = ["conference.registrations"];

        await StartAsync(topology: "None").ConfigureAwait(true);

        _transport.Modes.Should().BeEmpty();
        (await EntryAsync(TopologyCheck).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public async Task WithoutTheKey_ProvisionsInEveryEnvironment(string environment)
    {
        _transport.Missing = ["conference.registrations"];

        await StartAsync(environment).ConfigureAwait(true);

        _transport.Modes.Should().Equal(TopologyMode.Provision);
    }

    [Fact]
    public async Task MigratorHost_ChecksNoTopologyAndNoTransport()
    {
        _transport.Missing = ["conference.registrations"];
        _transport.Health = HealthCheckResult.Unhealthy();

        await StartAsync(migrator: true).ConfigureAwait(true);

        _transport.Modes.Should().BeEmpty();
        (await EntryAsync(TransportCheck).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task Checks_ReturnNoDetailOutsideDevelopment()
    {
        _store.Backlog = new OutboxBacklog(1, 1, _clock.Now);
        _transport.Health = HealthCheckResult.Unhealthy(
            "amqp://catalog@broker.internal refused", new TimeoutException("amqp://catalog@broker.internal"), new Dictionary<string, object> { ["host"] = "broker" });
        await StartAsync().ConfigureAwait(true);
        await MeasuredAsync().ConfigureAwait(true);

        var report = await ReportAsync().ConfigureAwait(true);

        report.Entries.Keys.Should().Contain([TransportCheck, TopologyCheck, OutboxCheck]);
        report.Entries.Values.Should().OnlyContain(entry => entry.Description == null && entry.Exception == null && entry.Data.Count == 0);
    }

    [Fact]
    public async Task Checks_InDevelopment_SayWhatIsWrong()
    {
        _transport.Health = HealthCheckResult.Unhealthy("The broker refused the connection.");
        await StartAsync(environment: Environments.Development).ConfigureAwait(true);

        var entry = await EntryAsync(TransportCheck).ConfigureAwait(true);

        (entry.Description, entry.Exception).Should().Be(("The broker refused the connection.", null));
    }

    [Fact]
    public async Task EachCheck_HasATimeoutOfTwoSeconds()
    {
        await StartAsync().ConfigureAwait(true);

        var registrations = _host!.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Where(registration => registration.Name.StartsWith("yaf.messaging.", StringComparison.Ordinal)).ToList();

        registrations.Select(registration => (registration.Name, registration.Timeout, string.Join(',', registration.Tags))).Should().BeEquivalentTo([
            (TransportCheck, TimeSpan.FromSeconds(2), YafHealthTags.Ready),
            (TopologyCheck, TimeSpan.FromSeconds(2), YafHealthTags.Startup),
            (OutboxCheck, TimeSpan.FromSeconds(2), YafHealthTags.Ready),
        ]);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IReadOnlyList<FakeLogRecord> Logs() => _host!.Services.GetFakeLogCollector().GetSnapshot();

    private Task<HealthReport> ReportAsync() =>
        _host!.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(registration => registration.Name.StartsWith("yaf.messaging.", StringComparison.Ordinal), Ct);

    private async Task<HealthReportEntry> EntryAsync(string name) => (await ReportAsync().ConfigureAwait(false)).Entries[name];

    // The relay measures after each claim and records the measurement before it waits for the poll interval; the claim that follows the
    // next wake-up shows that the measurement before it was recorded. A measurement taken before the test changed the backlog may be the one
    // recorded, so a test that changes it waits for two.
    private async Task MeasuredAsync()
    {
        await _store.UntilAsync(() => _store.Claims > 0, Ct).ConfigureAwait(false);
        var claims = _store.Claims;
        _clock.Advance(TimeSpan.FromSeconds(2));
        await _store.UntilAsync(() => _store.Claims > claims, Ct).ConfigureAwait(false);
    }

    // A host of the service conference.catalog with the test's store, transport and clock, in Production unless the test says otherwise.
    private async Task StartAsync(string environment = "Production", string? topology = null, bool migrator = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"catalog"),
            KeyValuePair.Create("Messaging:Transport", (string?)HealthTransport.Key),
            .. topology is null ? Array.Empty<KeyValuePair<string, string?>>() : [KeyValuePair.Create("Messaging:Topology", (string?)topology)],
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new NoRecorder());
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider));
        builder.Services.AddScoped<IOutboxStore>(_ => _store).AddKeyedSingleton<IMessageTransport>(HealthTransport.Key, _transport);
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // Claims nothing and measures the backlog the test sets; counts the claims and measurements of the relay.
    private sealed class BacklogStore : IOutboxStore
    {
        private readonly Lock _gate = new();
        private readonly List<(Func<bool> Done, TaskCompletionSource Reached)> _waiters = [];
        private int _claims;

        public OutboxBacklog Backlog { get; set; } = new(0, 0, null);

        public int Claims => Volatile.Read(ref _claims);

        public void Add(OutboxMessage message) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
        {
            Interlocked.Increment(ref _claims);
            Changed();
            return ValueTask.FromResult<IReadOnlyList<OutboxMessage>>([]);
        }

        public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct)
        {
            return ValueTask.FromResult(Backlog);
        }

        public Task UntilAsync(Func<bool> condition, CancellationToken ct)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _waiters.Add((condition, reached));
            }

            Changed();
            return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        private void Changed()
        {
            lock (_gate)
            {
                foreach (var waiter in _waiters.Where(waiter => waiter.Done()).ToList())
                {
                    _waiters.Remove(waiter);
                    waiter.Reached.SetResult();
                }
            }
        }
    }

    // A broker whose missing topology, health and failure the test sets; records each mode the topology was ensured in.
    private sealed class HealthTransport : IMessageTransport
    {
        public const string Key = "Health";

        private readonly List<TopologyMode> _modes = [];

        public string Name => "health";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public IReadOnlyList<string> Missing { get; set; } = [];

        public HealthCheckResult Health { get; set; } = HealthCheckResult.Healthy();

        public Exception? Failure { get; set; }

        public IReadOnlyList<TopologyMode> Modes
        {
            get
            {
                lock (_modes)
                {
                    return [.. _modes];
                }
            }
        }

        public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => throw new NotSupportedException();

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct)
        {
            lock (_modes)
            {
                _modes.Add(mode);
            }

            return ValueTask.FromResult(new TopologyReport(mode == TopologyMode.Validate ? Missing : []));
        }

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => Failure is { } failure ? throw failure : ValueTask.FromResult(Health);
    }

    private sealed class NoRecorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }
}
