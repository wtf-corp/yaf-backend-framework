using System.Collections.Concurrent;
using System.Security.Cryptography;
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
using YAF.Infrastructure.Cryptography;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §3.1 steps 3–4 (record the failure with backoff, park after Outbox:MaxAttempts), §8 outbox 5; 09 §8 (outbox.parked); 12 §7 (the relay's
// backoff is the one layer of retries); plan 0027, T19. Outbox:MaxAttempts is 3 here. The relay's backoff runs on the test's clock;
// what it logs after the store returned is awaited in real time (UntilLoggedAsync).
public sealed class OutboxRelayParkingTests : IDisposable
{
    private const string Type = "conference.catalog.room-booked.v1";
    private const int MaxAttempts = 3;

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly FailureStore _store;
    private readonly FailingTransport _transport = new();
    private readonly ConcurrentQueue<SecurityEvent> _events = [];
    private IHost? _host;

    public OutboxRelayParkingTests() => _store = new FailureStore(_clock.TimeProvider);

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task AfterMaxAttempts_TheRowIsParkedWithASecurityEvent()
    {
        var row = Row();
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await FailAsync(MaxAttempts).ConfigureAwait(true);
        await UntilLoggedAsync(TelemetryCatalog.OutboxRowParked).ConfigureAwait(true);

        _store.Failures.Select(f => (f.Attempts, f.Park)).Should().Equal((1, false), (2, false), (3, true));
        var parked = Events(SecurityEventTypes.OutboxParked).Should().ContainSingle().Subject;
        (parked.Severity, parked.Outcome, parked.Tenant, parked.Resource).Should()
            .Be((SecurityEventSeverity.Warning, SecurityEventOutcome.Failure, s_tenant, Type));
        var log = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxRowParked).Subject;
        (log.Level, log.GetStructuredStateValue("MessageId"), log.GetStructuredStateValue("Attempts")).Should().Be((LogLevel.Error, row.Id.ToString(), "3"));
    }

    [Fact]
    public async Task FailedPublish_RecordsTheAttemptTheBackoffAndTheError()
    {
        _store.Add(Row());

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Failures.Count == 1, Ct).ConfigureAwait(true);

        var failure = _store.Failures.Single();
        (failure.Attempts, failure.Park, failure.LastError).Should().Be((1, false, "System.TimeoutException: The broker did not confirm."));
        failure.NotBefore.Should().BeOnOrAfter(_clock.Now).And.BeOnOrBefore(_clock.Now + Backoff.Ceiling(1));
        await UntilLoggedAsync(TelemetryCatalog.OutboxPublishFailed).ConfigureAwait(true);
        var log = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.OutboxPublishFailed).Subject;
        (log.Level, log.GetStructuredStateValue("ExceptionType"), log.GetStructuredStateValue("Attempts")).Should()
            .Be((LogLevel.Warning, typeof(TimeoutException).ToString(), "1"));
        Events(SecurityEventTypes.OutboxParked).Should().BeEmpty();
    }

    // A broker's message may quote what it was sent; last_error keeps neither the stored envelope nor the published one, and is capped.
    [Fact]
    public async Task LastError_HoldsNoEnvelope()
    {
        var row = Row();
        _store.Add(row);
        _transport.Failure = new InvalidOperationException($"Refused {row.Envelope} {new string('x', 2000)}");

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Failures.Count == 1, Ct).ConfigureAwait(true);

        _store.Failures.Single().LastError.Should().StartWith("System.InvalidOperationException: Refused ").And.NotContain(row.Envelope)
            .And.NotContain("Hall 1").And.HaveLength(1000);
        Logs().Should().NotContain(r => r.Message.Contains("Hall 1", StringComparison.Ordinal) || r.Exception != null);
    }

    [Fact]
    public void Backoff_GrowsAndIsCapped()
    {
        var ceilings = Enumerable.Range(1, 12).Select(Backoff.Ceiling).ToList();

        ceilings.Take(4).Should().Equal(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8));
        ceilings.Should().BeInAscendingOrder().And.EndWith(TimeSpan.FromMinutes(5));
        Backoff.Ceiling(int.MaxValue).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Backoff_HasJitter()
    {
        var delays = Enumerable.Range(1, 20).Select(_ => Backoff.Delay(10)).ToList();

        delays.Distinct().Should().HaveCountGreaterThan(1);
        delays.Should().OnlyContain(d => d >= TimeSpan.Zero && d <= Backoff.Ceiling(10));
    }

    // The stored text is never published in place of the data (09 §6): a value that does not open is a failed attempt like a broker's refusal.
    [Fact]
    public async Task PayloadThatDoesNotOpen_CountsAsAFailedAttempt()
    {
        _store.Add(Row(data: "\"yaf1:not-a-protected-value\""));

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Failures.Count == 1, Ct).ConfigureAwait(true);

        var failure = _store.Failures.Single();
        (failure.Attempts, failure.LastError.StartsWith(typeof(CryptographicException).ToString(), StringComparison.Ordinal)).Should().Be((1, true));
        _transport.Attempts.Should().Be(0);
        Events(SecurityEventTypes.CryptoDecryptFailed).Should().ContainSingle();
    }

    [Fact]
    public async Task ParkedRow_IsNotClaimedAgain()
    {
        _store.Add(Row());
        await StartAsync().ConfigureAwait(true);
        await FailAsync(MaxAttempts).ConfigureAwait(true);
        var claims = _store.Claims;

        _clock.Advance(Backoff.Cap);
        await _store.UntilAsync(store => store.Claims > claims, Ct).ConfigureAwait(true);

        (_transport.Attempts, _store.Failures.Count).Should().Be((MaxAttempts, MaxAttempts));
    }

    // A batch whose row failed and was not parked took nothing out of the backlog, so the relay measures and waits for the poll interval rather
    // than claim again at once (plan 0029, T2).
    [Fact]
    public async Task BatchThatSettlesNothing_IsNotClaimedAgainAtOnce()
    {
        _store.Add(Row());

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures == 1, Ct).ConfigureAwait(true);
        var beforeTheTick = (_store.Claims, _store.Failures.Count);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await _store.UntilAsync(store => store.Claims == 2, Ct).ConfigureAwait(true);

        beforeTheTick.Should().Be((1, 1));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IReadOnlyList<FakeLogRecord> Logs() => _host!.Services.GetFakeLogCollector().GetSnapshot();

    // The relay logs a failed publish, and records the parking's security event and then logs it, after the store has recorded the failure
    // (06 §3.1), so the log is awaited in real time, as Eventually does.
    private async Task UntilLoggedAsync(int eventId)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!Logs().Any(r => r.Id.Id == eventId))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token).ConfigureAwait(true);
        }
    }

    private List<SecurityEvent> Events(string type) => [.. _events.Where(e => e.Type == type)];

    // Lets the relay fail the row the given number of times: after each recorded failure the clock moves past the longest backoff.
    private async Task FailAsync(int times)
    {
        for (var n = 1; n <= times; n++)
        {
            await _store.UntilAsync(store => store.Failures.Count == n, Ct).ConfigureAwait(true);
            _clock.Advance(Backoff.Cap);
        }
    }

    private OutboxMessage Row(string data = """{"room":"Hall 1"}""")
    {
        var id = MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000001"));
        var envelope = $$$"""{"id":"{{{id}}}","type":"{{{Type}}}","yaftenant":"{{{s_tenant}}}","data":{{{data}}}}""";
        return new OutboxMessage(id, s_tenant, Type, envelope, _clock.Now);
    }

    // A host of the service conference.catalog with the test's store, failing transport, clock, recorder and a generated messaging key.
    private async Task StartAsync()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"catalog"),
            KeyValuePair.Create("Messaging:Transport", (string?)FailingTransport.Key),
            KeyValuePair.Create("Outbox:MaxAttempts", (string?)"3"),
            KeyValuePair.Create("Encryption:Keys:messaging:2026-12", (string?)Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create("Encryption:Current:messaging", (string?)"2026-12"),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new Recorder(_events));
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddMetrics().AddYafEncryption();
        builder.Services.AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider));
        builder.Services.AddScoped<IOutboxStore>(_ => _store).AddKeyedSingleton<IMessageTransport>(FailingTransport.Key, _transport);
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // Claims due rows by id, leaves out parked ones as the persistence package's store does, and records each failure the relay reports.
    private sealed class FailureStore(TimeProvider time) : IOutboxStore
    {
        private readonly Lock _gate = new();
        private readonly List<OutboxMessage> _rows = [];
        private readonly List<RecordedFailure> _failures = [];
        private readonly List<(Func<bool> Done, TaskCompletionSource Reached)> _waiters = [];
        private int _claims;
        private int _measures;

        public int Claims => Locked(() => _claims);

        public int Measures => Locked(() => _measures);

        public IReadOnlyList<RecordedFailure> Failures => Locked(() => (IReadOnlyList<RecordedFailure>)[.. _failures]);

        public void Add(OutboxMessage message) => Locked(() => { _rows.Add(message); return 0; });

        // A claim lasts until the relay reports the row, so the claim's expiry plays no part here.
        public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct) => ValueTask.FromResult(Locked(() =>
        {
            _claims++;
            var now = time.GetUtcNow();
            IReadOnlyList<OutboxMessage> due =
                [.. _rows.Where(row => !_failures.Any(f => f.Id == row.Id && f.Park) && row.NotBefore <= now).OrderBy(row => row.Id.Value)];
            Changed();
            return due;
        }));

        public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct)
        {
            lock (_gate)
            {
                var index = _rows.FindIndex(row => row.Id == id);
                var row = _rows[index];
                _rows[index] = new OutboxMessage(row.Id, row.TenantId, row.Type, row.Envelope, row.CreatedAt) { NotBefore = notBefore, Attempts = attempts };
                _failures.Add(new RecordedFailure(id, attempts, notBefore, lastError, park));
                Changed();
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct) => throw new NotSupportedException();

        // Counts the relay's measurements; what they find plays no part here.
        public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct) => ValueTask.FromResult(Locked(() =>
        {
            _measures++;
            Changed();
            return new OutboxBacklog(0, 0, null);
        }));

        public Task UntilAsync(Func<FailureStore, bool> condition, CancellationToken ct)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _waiters.Add((() => condition(this), reached));
                Changed();
            }

            return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        private T Locked<T>(Func<T> action)
        {
            lock (_gate)
            {
                return action();
            }
        }

        private void Changed()
        {
            foreach (var waiter in _waiters.Where(waiter => waiter.Done()).ToList())
            {
                _waiters.Remove(waiter);
                waiter.Reached.SetResult();
            }
        }
    }

    private sealed record RecordedFailure(MessageId Id, int Attempts, DateTimeOffset NotBefore, string LastError, bool Park);

    // Refuses every publish with Failure, as a broker that does not confirm.
    private sealed class FailingTransport : IMessageTransport
    {
        public const string Key = "Failing";

        public string Name => "failing";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public Exception Failure { get; set; } = new TimeoutException("The broker did not confirm.");

        // Written by the relay's one loop only; the test reads it after awaiting what the relay recorded.
        public int Attempts { get; private set; }

        public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct)
        {
            Attempts++;
            throw Failure;
        }

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => throw new NotSupportedException();

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => ValueTask.FromResult(new TopologyReport([]));

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());
    }

    private sealed class Recorder(ConcurrentQueue<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Enqueue(securityEvent);
    }
}
