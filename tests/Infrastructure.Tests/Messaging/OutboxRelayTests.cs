using System.Text;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Messaging.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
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

// 06 §3.1 steps 1–3 (claim, publish, mark) and wake-up (poll, local signal); 05 §4 (standing elevation); 07 §4 (heartbeat); plan 0027, T18.
// Time is the test's clock: the relay waits on it, never on the wall clock.
public sealed class OutboxRelayTests : IDisposable
{
    private const string Type = "conference.catalog.room-booked.v1";

    private static readonly TimeSpan s_poll = TimeSpan.FromSeconds(2);
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly InMemoryOutboxStore _store;
    private readonly GatedTransport _transport = new();
    private readonly Recorder _recorder = new();
    private IHost? _host;

    public OutboxRelayTests() => _store = new InMemoryOutboxStore(_clock.TimeProvider);

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task ClaimedRow_IsPublishedThenMarked()
    {
        var row = Row(1, partitionKey: "session-1");
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);

        var sent = _transport.Sent.Should().ContainSingle().Subject;
        (sent.Id, sent.Type, Encoding.UTF8.GetString(sent.Body.Span), sent.PartitionKey)
            .Should().Be((row.Id.ToString(), Type, row.Envelope, "0193b2c4-0000-7000-8000-000000000001:session-1"));
    }

    [Fact]
    public async Task RowWithoutAKey_IsPublishedWithoutOne()
    {
        var row = Row(1);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);

        _transport.Sent.Should().ContainSingle().Which.PartitionKey.Should().BeNull();
    }

    [Fact]
    public async Task Publish_IsAwaitedBeforeTheMark()
    {
        var row = Row(1);
        _store.Add(row);
        var release = _transport.Hold();

        await StartAsync().ConfigureAwait(true);
        await _transport.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);
        var markedWhilePublishing = _store.Published.ToList();
        release.SetResult();
        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);

        markedWhilePublishing.Should().BeEmpty();
    }

    [Fact]
    public async Task Signal_WakesTheRelayBeforeThePollInterval()
    {
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);
        var row = Row(1);
        _store.Add(row);

        _host!.Services.GetRequiredService<IOutboxSignal>().Notify();

        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);
        _clock.Now.Should().Be(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task PollInterval_WakesItWithoutASignal()
    {
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);
        var row = Row(1);
        _store.Add(row);

        _clock.Advance(s_poll);

        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);
    }

    // Outbox:BatchSize is 2 here: the first claim is full, so the third row goes out without a signal or a tick.
    [Fact]
    public async Task FullBatch_IsFollowedByAnotherClaimAtOnce()
    {
        _store.Add(Row(1));
        _store.Add(Row(2));
        _store.Add(Row(3));

        await StartAsync().ConfigureAwait(true);

        await _store.UntilAsync(store => store.Published.Count == 3, Ct).ConfigureAwait(true);
        _store.Claims.Should().BeGreaterThanOrEqualTo(2);
    }

    // A claim takes one row of a key at a time; a batch that published a row is followed by another claim at once (06 §3.1; #1473).
    [Fact]
    public async Task RowsOfOneKey_GoOutWithoutATick()
    {
        _store.Add(Row(1, partitionKey: "session-1"));
        _store.Add(Row(2, partitionKey: "session-1"));
        _store.Add(Row(3, partitionKey: "session-1"));

        await StartAsync().ConfigureAwait(true);

        await _store.UntilAsync(store => store.Published.Count == 3, Ct).ConfigureAwait(true);
        _clock.Now.Should().Be(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    }

    // A drain that outlasts the poll interval measures the backlog once it has passed and goes on at once: the first measurement finds the two
    // rows the drain had not reached, the second none.
    [Fact]
    public async Task LongDrain_MeasuresTheBacklogEachPollInterval()
    {
        _store.Add(Row(1, partitionKey: "session-1"));
        _store.Add(Row(2, partitionKey: "session-1"));
        _store.Add(Row(3, partitionKey: "session-1"));
        var release = _transport.Hold();
        await StartAsync().ConfigureAwait(true);
        await _transport.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);

        _clock.Advance(s_poll);
        release.SetResult();

        await _store.UntilAsync(store => store.Measured.Count == 2, Ct).ConfigureAwait(true);
        _store.Measured.Should().Equal(2, 0);
        _store.Published.Should().HaveCount(3);
    }

    [Fact]
    public async Task Start_RecordsOneElevationWithReasonOutboxRelay()
    {
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);
        _clock.Advance(s_poll);
        await _store.UntilAsync(store => store.Claims >= 2, Ct).ConfigureAwait(true);

        var started = _recorder.Events.Where(e => e.Type == SecurityEventTypes.ElevationStarted).ToList();

        started.Should().ContainSingle().Which.Reason.Should().Be("outbox-relay");
    }

    // A relay stuck in a publish for three intervals turns liveness unhealthy (07 §4).
    [Fact]
    public async Task Heartbeat_IsRegistered()
    {
        _store.Add(Row(1));
        _transport.Hold();
        await StartAsync().ConfigureAwait(true);
        await _transport.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);

        _clock.Advance(s_poll * 3);

        _host!.Services.GetRequiredService<HeartbeatRegistry>().AnyStalled().Should().BeTrue();
    }

    [Fact]
    public async Task MigratorHost_DoesNotRelay()
    {
        _store.Add(Row(1));

        await StartAsync(migrator: true).ConfigureAwait(true);
        var relay = _host!.Services.GetServices<IHostedService>().OfType<OutboxRelay>().Single();
        await relay.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);

        (_store.Claims, _recorder.Events.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task HostWithoutAnOutboxStore_DoesNotRelay()
    {
        await StartAsync(withStore: false).ConfigureAwait(true);
        var relay = _host!.Services.GetServices<IHostedService>().OfType<OutboxRelay>().Single();
        await relay.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);

        (_store.Claims, _recorder.Events.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task Start_LogsThatItPolls()
    {
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);

        var record = _host!.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxRelayStarted).Subject;

        (record.Level, record.GetStructuredStateValue("PollInterval")).Should().Be((LogLevel.Information, s_poll.ToString()));
    }

    // The message of a store's exception may hold a value of a row (12 §2 rule 3), so only its type is logged.
    [Fact]
    public async Task StoreFailure_IsLoggedByTypeAndTheLoopGoesOn()
    {
        var row = Row(1);
        _store.Add(row);
        _store.FailNextClaim = new InvalidOperationException("attendee-0001@example.test");
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);

        _clock.Advance(s_poll);

        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);
        var logs = _host!.Services.GetFakeLogCollector().GetSnapshot();
        var record = logs.Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxRelayFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(InvalidOperationException).ToString()));
        record.Message.Should().Be("A run of the outbox relay failed with System.InvalidOperationException; the next run claims again");
        logs.Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // An exception that reaches the relay's loop once the host stops is logged by its type only, never with its message or the exception, and
    // does not reach the host, which would log both (12 §2 rule 3; 06 §7; #1430).
    [Fact]
    public async Task ExceptionDuringStop_IsLoggedByTypeOnly()
    {
        _store.Add(Row(1));
        _transport.Hold();
        _transport.FailOnStop = new InvalidOperationException("attendee-0001@example.test");
        await StartAsync().ConfigureAwait(true);
        await _transport.Entered.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(true);

        await _host!.StopAsync(Ct).ConfigureAwait(true);

        var logs = _host.Services.GetFakeLogCollector().GetSnapshot();
        var record = logs.Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxRelayFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(InvalidOperationException).ToString()));
        record.Message.Should().Be("A run of the outbox relay failed with System.InvalidOperationException; the relay has stopped");
        logs.Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // 06 §7: the release of the claims while the host stops fails; 12 §2 rule 3: it is logged by the exception's type, never its message.
    [Fact]
    public async Task ReleaseFailingDuringStop_IsLoggedByTypeOnly()
    {
        _store.FailRelease = new InvalidOperationException("attendee-0001@example.test");
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);

        await _host!.StopAsync(Ct).ConfigureAwait(true);

        var logs = _host.Services.GetFakeLogCollector().GetSnapshot();
        var record = logs.Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxRelayFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(InvalidOperationException).ToString()));
        record.Message.Should().Be("A run of the outbox relay failed with System.InvalidOperationException; the relay has stopped");
        logs.Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    [Fact]
    public async Task DelayedRow_IsHeldUntilNotBefore()
    {
        var row = Row(1, notBefore: _clock.Now.AddSeconds(5));
        _store.Add(row);
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Claims >= 1, Ct).ConfigureAwait(true);
        _clock.Advance(s_poll);
        await _store.UntilAsync(store => store.Claims >= 2, Ct).ConfigureAwait(true);
        _clock.Advance(s_poll);
        await _store.UntilAsync(store => store.Claims >= 3, Ct).ConfigureAwait(true);
        var publishedBeforeDue = _store.Published.ToList();

        _clock.Advance(s_poll);

        await _store.UntilAsync(store => store.Published.Contains(row.Id), Ct).ConfigureAwait(true);
        publishedBeforeDue.Should().BeEmpty();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OutboxMessage Row(int n, string? partitionKey = null, DateTimeOffset? notBefore = null)
    {
        var id = MessageId.From(Guid.Parse($"0193b2c4-1111-7000-8000-00000000000{n}"));
        var envelope = $$$"""{"id":"{{{id}}}","type":"{{{Type}}}","yaftenant":"{{{s_tenant}}}","data":{"room":"Hall {{{n}}}"}}""";
        return new OutboxMessage(id, s_tenant, Type, envelope, _clock.Now) { PartitionKey = partitionKey, NotBefore = notBefore ?? _clock.Now };
    }

    // A host of the service conference.catalog with the test's store (unless withStore is false), transport, clock, recorder and heartbeat registry.
    private async Task StartAsync(bool migrator = false, bool withStore = true)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"catalog"),
            KeyValuePair.Create("Messaging:Transport", (string?)GatedTransport.Key),
            KeyValuePair.Create("Outbox:BatchSize", (string?)"2"),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(_recorder);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IHeartbeatRegistry>(provider => provider.GetRequiredService<HeartbeatRegistry>());
        builder.Services.AddKeyedSingleton<IMessageTransport>(GatedTransport.Key, _transport);
        if (withStore)
        {
            builder.Services.AddScoped<IOutboxStore>(_ => _store);
        }

        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // Records what the relay publishes; Hold makes each publish wait until the test completes the returned source or the host stops.
    private sealed class GatedTransport : IMessageTransport
    {
        public const string Key = "Gated";

        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<OutgoingMessage> _sent = [];
        private TaskCompletionSource? _gate;

        public string Name => "gated";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public Task Entered => _entered.Task;

        public IReadOnlyList<OutgoingMessage> Sent
        {
            get
            {
                lock (_sent)
                {
                    return [.. _sent];
                }
            }
        }

        // Thrown in place of the cancellation by a held publish once the host stops.
        public Exception? FailOnStop { get; set; }

        public TaskCompletionSource Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct)
        {
            _entered.TrySetResult();
            if (_gate is { } gate)
            {
                try
                {
                    await gate.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (FailOnStop is { } failure)
                {
                    throw failure;
                }
            }

            lock (_sent)
            {
                _sent.Add(message);
            }
        }

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => throw new NotSupportedException();

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => ValueTask.FromResult(new TopologyReport([]));

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());
    }

    private sealed class Recorder : ISecurityEventRecorder
    {
        private readonly List<SecurityEvent> _events = [];

        public IReadOnlyList<SecurityEvent> Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public void Record(SecurityEvent securityEvent)
        {
            lock (_events)
            {
                _events.Add(securityEvent);
            }
        }
    }
}
