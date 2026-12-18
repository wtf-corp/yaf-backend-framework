using System.Diagnostics;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 12 §4 (row "Outbox publish": span send {topic}, producer, linked to the trace that wrote the row), §5 (the outbox counters by type and the
// gauges by context, no tenant or user id as a dimension), §9 item 2; 06 §3.1 (metrics); research §2 and deviation 13 of plan 0027 (the
// attribute names of the conventions' version 1.37.0); plan 0027, T20. Outbox:MaxAttempts is 2 here. Time is the test's clock; nothing sleeps
// but the read of the gauges, which waits in real time.
public sealed class OutboxRelayTelemetryTests : IDisposable
{
    private const string Booked = "conference.catalog.room-booked.v1";
    private const string Cancelled = "conference.catalog.room-cancelled.v1";
    private const string Topic = "conference.catalog.events";
    private const string Payload = "Hall 7";
    private const string WritingTrace = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000a1"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000b1"));
    private static readonly string s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000c1")).ToString();

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly TelemetryStore _store;
    private readonly RefusingTransport _transport = new();
    private readonly SpanCapture _spans = new();
    private IRedactorProvider? _redactors;
    private IHost? _host;

    public OutboxRelayTelemetryTests() => _store = new TelemetryStore(_clock.TimeProvider);

    public void Dispose()
    {
        _host?.Dispose();
        _spans.Dispose();
    }

    [Fact]
    public async Task Publish_StartsAProducerSpanLinkedToTheWritingTrace()
    {
        var row = Row(1, Booked);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        var span = _spans.Of(row).Should().ContainSingle().Subject;
        var writing = ActivityContext.Parse(WritingTrace, null);
        span.Kind.Should().Be(ActivityKind.Producer);
        span.Links.Select(link => (link.Context.TraceId, link.Context.SpanId)).Should().Equal((writing.TraceId, writing.SpanId));
        span.TraceId.Should().NotBe(writing.TraceId);
    }

    [Fact]
    public async Task Span_IsNamedSendAndTheTopic()
    {
        var row = Row(1, Booked);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        _spans.Of(row).Should().ContainSingle().Which.DisplayName.Should().Be($"send {Topic}");
    }

    [Fact]
    public async Task Span_HasTheMessagingAttributes()
    {
        var row = Row(1, Booked);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        var span = _spans.Of(row).Should().ContainSingle().Subject;
        span.TagObjects.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["messaging.system"] = "refusing",
            ["messaging.operation.name"] = "send",
            ["messaging.operation.type"] = "send",
            ["messaging.destination.name"] = Topic,
            ["messaging.message.id"] = row.Id.ToString(),
        });
        span.Status.Should().Be(ActivityStatusCode.Unset);
    }

    // 12 §1: the correlation id the envelope carries is an attribute of the span.
    [Fact]
    public async Task Span_CarriesTheCorrelationIdOfTheEnvelope()
    {
        var row = Row(1, Booked, correlation: s_correlation);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        _spans.Of(row).Should().ContainSingle().Which.GetTagItem("yaf.correlation_id").Should().Be(s_correlation);
    }

    // 12 §1, §3: the correlation id is Internal and is set through YafActivity, so a host's redactor for Internal applies to it.
    [Fact]
    public async Task Span_CorrelationIdPassesTheRedactionPolicy()
    {
        _redactors = new PrefixingInternalRedactorProvider();
        var row = Row(1, Booked, correlation: s_correlation);
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        _spans.Of(row).Should().ContainSingle().Which.GetTagItem("yaf.correlation_id").Should().Be(Redacted(s_correlation));
    }

    // As an envelope without a valid traceparent gets no link, one without a valid yafcorrelation gets no correlation id; it is published.
    [Fact]
    public async Task EnvelopeWithoutAValidCorrelationId_IsPublishedWithoutTheTag()
    {
        var row = Row(1, Booked, correlation: "not-a-correlation-id");
        _store.Add(row);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Published.Count == 1 && store.Measures >= 1, Ct).ConfigureAwait(true);

        _spans.Of(row).Should().ContainSingle().Which.TagObjects.Select(tag => tag.Key).Should().NotContain("yaf.correlation_id");
    }

    // Each failed attempt is counted, the last one also as parked; the published row is counted once.
    [Fact]
    public async Task Published_Failed_Parked_AreCountedByType()
    {
        _store.Add(Row(1, Booked));
        _store.Add(Row(2, Cancelled));
        _transport.Refused = Cancelled;
        Build();
        using var published = Collect<long>(TelemetryCatalog.OutboxPublishedMetric);
        using var failed = Collect<long>(TelemetryCatalog.OutboxFailedMetric);
        using var parked = Collect<long>(TelemetryCatalog.OutboxParkedMetric);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);
        _clock.Advance(Backoff.Cap);
        await _store.UntilAsync(store => store.Parked.Count == 1 && store.Measures >= 2, Ct).ConfigureAwait(true);

        Counted(published).Should().Equal((Booked, 1L));
        Counted(failed).Should().Equal((Cancelled, 1L), (Cancelled, 1L));
        Counted(parked).Should().Equal((Cancelled, 1L));
    }

    // The gauges hold what MeasureAsync found after the last cycle: the open rows, and the age of the oldest at the time of reading.
    [Fact]
    public async Task Pending_AndLag_FollowTheBacklog()
    {
        _store.Add(Row(1, Booked, createdAgo: TimeSpan.FromSeconds(30), dueIn: TimeSpan.FromSeconds(3)));
        Build();
        using var pending = Collect<long>(TelemetryCatalog.OutboxPendingMetric);
        using var lag = Collect<double>(TelemetryCatalog.OutboxLagMetric);
        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);
        var before = await ObserveAsync(pending, lag, (1L, 30d, "catalog")).ConfigureAwait(true);

        _clock.Advance(TimeSpan.FromSeconds(4));
        await _store.UntilAsync(store => store.Published.Count == 1 && store.Measures >= 2, Ct).ConfigureAwait(true);
        var after = await ObserveAsync(pending, lag, (0L, 0d, "catalog")).ConfigureAwait(true);

        before.Should().Be((1L, 30d, "catalog"));
        after.Should().Be((0L, 0d, "catalog"));
    }

    [Fact]
    public async Task NoTenantOrUserId_IsAMetricDimension()
    {
        _store.Add(Row(1, Booked));
        _store.Add(Row(2, Cancelled));
        _transport.Refused = Cancelled;
        Build();
        using var published = Collect<long>(TelemetryCatalog.OutboxPublishedMetric);
        using var failed = Collect<long>(TelemetryCatalog.OutboxFailedMetric);
        using var parked = Collect<long>(TelemetryCatalog.OutboxParkedMetric);
        using var pending = Collect<long>(TelemetryCatalog.OutboxPendingMetric);
        using var lag = Collect<double>(TelemetryCatalog.OutboxLagMetric);

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);
        _clock.Advance(Backoff.Cap);
        await _store.UntilAsync(store => store.Parked.Count == 1 && store.Measures >= 2, Ct).ConfigureAwait(true);
        pending.RecordObservableInstruments();
        lag.RecordObservableInstruments();

        var tags = new[] { published, failed, parked, pending }.SelectMany(c => c.GetMeasurementSnapshot()).SelectMany(m => m.Tags)
            .Concat(lag.GetMeasurementSnapshot().SelectMany(m => m.Tags)).ToList();
        tags.Select(tag => tag.Key).Distinct().Should().BeEquivalentTo("type", "context");
        tags.Select(tag => tag.Value?.ToString()).Should().NotContain(value => value!.Contains(s_tenant.ToString(), StringComparison.Ordinal)
            || value.Contains(s_user.ToString(), StringComparison.Ordinal));
    }

    // A broker's refusal may quote what it was sent: the failed span holds the exception's type, never its message or the envelope.
    [Fact]
    public async Task NoPayload_IsInAnyAttribute()
    {
        var sent = Row(1, Booked);
        var refused = Row(2, Cancelled);
        _store.Add(sent);
        _store.Add(refused);
        _transport.Refused = Cancelled;

        await StartAsync().ConfigureAwait(true);
        await _store.UntilAsync(store => store.Measures >= 1, Ct).ConfigureAwait(true);

        var spans = _spans.Of(sent).Concat(_spans.Of(refused)).ToList();
        spans.Should().HaveCount(2);
        var failed = spans.Single(span => span.Status == ActivityStatusCode.Error);
        failed.GetTagItem("error.type").Should().Be(typeof(TimeoutException).ToString());
        spans.SelectMany(span => span.TagObjects).Select(tag => tag.Value?.ToString()).Should()
            .NotContain(value => value!.Contains(Payload, StringComparison.Ordinal) || value.Contains(s_tenant.ToString(), StringComparison.Ordinal)
                || value.Contains(s_user.ToString(), StringComparison.Ordinal));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Redacted(string value) => $"redacted:{value}";

    private static List<(string Type, long Value)> Counted(MetricCollector<long> collector) =>
        [.. collector.GetMeasurementSnapshot().Select(m => ((string)m.Tags["type"]!, m.Value))];

    // The store counts a measurement before the relay hands it to the gauges (OutboxRelay.Cycle.MeasureAsync, #1573), so the gauges may still
    // report nothing, or the previous cycle's backlog: reads them until they report the awaited values, for at most 10 s, and returns the
    // last reading.
    private static async Task<(long Pending, double Lag, string? Context)?> ObserveAsync(
        MetricCollector<long> pending, MetricCollector<double> lag, (long, double, string?) awaited)
    {
        var started = TimeProvider.System.GetTimestamp();
        var seen = Observe(pending, lag);
        while (seen != awaited && TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), Ct).ConfigureAwait(false);
            seen = Observe(pending, lag);
        }

        return seen;
    }

    private static (long Pending, double Lag, string? Context)? Observe(MetricCollector<long> pending, MetricCollector<double> lag)
    {
        pending.RecordObservableInstruments();
        lag.RecordObservableInstruments();
        return pending.LastMeasurement is { } count && lag.LastMeasurement is { } age ? (count.Value, age.Value, count.Tags["context"] as string) : null;
    }

    private MetricCollector<T> Collect<T>(string instrument)
        where T : struct => new(_host!.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), TelemetryCatalog.InfrastructureSource, instrument);

    // An envelope as the publisher writes it: the writing trace's traceparent, the tenant, the initiating user and the data; with correlation,
    // also yafcorrelation with that text.
    private OutboxMessage Row(int n, string type, TimeSpan createdAgo = default, TimeSpan dueIn = default, string? correlation = null)
    {
        var id = MessageId.From(Guid.Parse($"0193b2c4-2020-7000-8000-00000000000{n}"));
        var yafcorrelation = correlation is null ? string.Empty : $"\"yafcorrelation\":\"{correlation}\",";
        var envelope = $$$"""{"id":"{{{id}}}","type":"{{{type}}}","traceparent":"{{{WritingTrace}}}","yaftenant":"{{{s_tenant}}}",{{{yafcorrelation}}}"yafinitiator":"user:{{{s_user}}}","data":{"room":"{{{Payload}}}"}}""";
        _spans.Watch(id);
        return new OutboxMessage(id, s_tenant, type, envelope, _clock.Now - createdAgo) { NotBefore = _clock.Now + dueIn };
    }

    private async Task StartAsync()
    {
        if (_host is null)
        {
            Build();
        }

        await _host!.StartAsync(Ct).ConfigureAwait(false);
    }

    // A host of the service conference.catalog with the test's store, transport and clock, built before the start so that a collector sees
    // the first cycle.
    private void Build()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"catalog"),
            KeyValuePair.Create("Messaging:Transport", (string?)RefusingTransport.Key),
            KeyValuePair.Create("Outbox:MaxAttempts", (string?)"2"),
        ]);
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new Recorder());
        if (_redactors is not null)
        {
            builder.Services.AddSingleton(_redactors);
        }

        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider));
        builder.Services.AddScoped<IOutboxStore>(_ => _store).AddKeyedSingleton<IMessageTransport>(RefusingTransport.Key, _transport);
        builder.AddYafMessaging(messaging => messaging.UseTransportFromConfiguration());
        _host = builder.Build();
    }

    // Collects the stopped spans of source YAF.Infrastructure.Messaging whose message id is one of this test's rows; the source is static, so
    // other tests' relays publish through it at the same time.
    private sealed class SpanCapture : IDisposable
    {
        private readonly HashSet<string> _ids = [];
        private readonly List<Activity> _stopped = [];
        private readonly ActivityListener _listener;

        public SpanCapture()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == TelemetryCatalog.InfrastructureMessagingSource,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    lock (_stopped)
                    {
                        if (_ids.Contains(activity.GetTagItem("messaging.message.id") as string ?? string.Empty))
                        {
                            _stopped.Add(activity);
                        }
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Watch(MessageId id)
        {
            lock (_stopped)
            {
                _ids.Add(id.ToString());
            }
        }

        public List<Activity> Of(OutboxMessage row)
        {
            lock (_stopped)
            {
                return [.. _stopped.Where(span => (string?)span.GetTagItem("messaging.message.id") == row.Id.ToString())];
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    // Claims due rows that are neither published nor parked, records what the relay reports, and measures the open rows as the persistence
    // package's store does. A test awaits a state; measuring is the relay's last step of a cycle.
    private sealed class TelemetryStore(TimeProvider time) : IOutboxStore
    {
        private readonly Lock _gate = new();
        private readonly List<OutboxMessage> _rows = [];
        private readonly List<MessageId> _published = [];
        private readonly List<MessageId> _parked = [];
        private readonly List<(Func<bool> Done, TaskCompletionSource Reached)> _waiters = [];
        private int _measures;

        public int Measures => Locked(() => _measures);

        public IReadOnlyList<MessageId> Published => Locked(() => (IReadOnlyList<MessageId>)[.. _published]);

        public IReadOnlyList<MessageId> Parked => Locked(() => (IReadOnlyList<MessageId>)[.. _parked]);

        public void Add(OutboxMessage message) => Locked(() => { _rows.Add(message); return 0; });

        public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct) => ValueTask.FromResult(Locked(() =>
        {
            var now = time.GetUtcNow();
            return (IReadOnlyList<OutboxMessage>)[.. Open().Where(row => !_parked.Contains(row.Id) && row.NotBefore <= now).OrderBy(row => row.Id.Value)];
        }));

        public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => Change(() => _published.Add(id));

        public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct) =>
            Change(() =>
            {
                var index = _rows.FindIndex(row => row.Id == id);
                var row = _rows[index];
                _rows[index] = new OutboxMessage(row.Id, row.TenantId, row.Type, row.Envelope, row.CreatedAt) { NotBefore = notBefore, Attempts = attempts };
                if (park)
                {
                    _parked.Add(id);
                }
            });

        public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct) => ValueTask.FromResult(Locked(() =>
        {
            var open = Open().ToList();
            _measures++;
            Changed();
            return new OutboxBacklog(open.Count, open.Count(row => _parked.Contains(row.Id)), open.Count == 0 ? null : open.Min(row => row.CreatedAt));
        }));

        public Task UntilAsync(Func<TelemetryStore, bool> condition, CancellationToken ct)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _waiters.Add((() => condition(this), reached));
                Changed();
            }

            return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        private IEnumerable<OutboxMessage> Open() => _rows.Where(row => !_published.Contains(row.Id));

        private ValueTask Change(Action action)
        {
            lock (_gate)
            {
                action();
                Changed();
            }

            return ValueTask.CompletedTask;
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

    // Confirms every publish but those of type Refused, which it refuses with a message that quotes the envelope, as a broker might.
    private sealed class RefusingTransport : IMessageTransport
    {
        public const string Key = "Refusing";

        public string Name => "refusing";

        public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

        public string? Refused { get; set; }

        public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => message.Type == Refused
            ? throw new TimeoutException($"Not confirmed: {System.Text.Encoding.UTF8.GetString(message.Body.Span)}")
            : ValueTask.CompletedTask;

        public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => throw new NotSupportedException();

        public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => ValueTask.FromResult(new TopologyReport([]));

        public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());
    }

    // Prefixes Internal values with "redacted:"; leaves every other value as it is.
    private sealed class PrefixingInternalRedactorProvider : IRedactorProvider
    {
        private static readonly DataClassificationSet s_internal = new(YafTaxonomy.Internal);

        public Redactor GetRedactor(DataClassificationSet classifications) =>
            s_internal.Equals(classifications) ? new PrefixingRedactor() : NullRedactor.Instance;
    }

    private sealed class PrefixingRedactor : Redactor
    {
        public override int GetRedactedLength(ReadOnlySpan<char> input) => Redacted(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var redacted = Redacted(source.ToString());
            redacted.AsSpan().CopyTo(destination);
            return redacted.Length;
        }
    }

    private sealed class Recorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }
}
