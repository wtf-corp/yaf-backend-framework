using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 12 §4 (row "Message processing": span process {queue}, consumer, linked to the producer's context from the envelope, with the delivery
// count and the envelope's correlation id), §1 and §3 (yaf.correlation_id through the redaction policy), §5
// (yaf.messaging.process.duration by consumer and outcome; yaf.inbox.duplicates by consumer; yaf.messaging.ignored and
// yaf.messaging.dead_lettered by type and reason), §2 rule 6 and §9 items 1 and 3 (the consumer's log scope: the system principal and the
// pseudonymised initiator, no clear user id in any record); 06 §4 step 3, §8 envelope 2; research §2; plan 0027, T23; plan 0035, T6.
public sealed class ConsumerTelemetryTests : IDisposable
{
    private const string Queue = "conference.registrations";
    private const string SeatReleased = "conference.catalog.seat-released.v1";
    private const string ProducerTrace = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000c1"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000c2"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2323-7000-8000-000000000001"));

    private readonly SpanCapture _spans = new();
    private IRedactorProvider _redactors = new PseudonymisingRedactorProvider();
    private IHost? _host;
    private Action<IServiceCollection>? _configure;

    public void Dispose()
    {
        _host?.Dispose();
        _spans.Dispose();
    }

    [Fact]
    public async Task Process_IsAConsumerSpanLinkedToTheProducersContext()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(1, "Hall A", ProducerTrace).ConfigureAwait(true);

        var span = _spans.Of(Id(1)).Should().ContainSingle().Subject;
        var producer = ActivityContext.Parse(ProducerTrace, null);
        span.Kind.Should().Be(ActivityKind.Consumer);
        span.Links.Select(link => (link.Context.TraceId, link.Context.SpanId)).Should().Equal((producer.TraceId, producer.SpanId));
        span.TraceId.Should().NotBe(producer.TraceId);
    }

    [Fact]
    public async Task Span_IsNamedProcessAndTheQueue_WithDeliveryCount()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(2, "Hall A", ProducerTrace, deliveryCount: 3).ConfigureAwait(true);

        var span = _spans.Of(Id(2)).Should().ContainSingle().Subject;
        span.DisplayName.Should().Be($"process {Queue}");
        span.TagObjects.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["messaging.system"] = "capturing",
            ["messaging.operation.name"] = "process",
            ["messaging.operation.type"] = "process",
            ["messaging.destination.subscription.name"] = Queue,
            ["messaging.message.id"] = Id(2).ToString(),
            ["yaf.messaging.delivery_count"] = 3,
            ["yaf.correlation_id"] = s_correlation.ToString(),
        });
    }

    // 12 §1: the correlation id the envelope carries is an attribute of the span, as on the relay's send {topic}.
    [Fact]
    public async Task Span_CarriesTheCorrelationIdOfTheEnvelope()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(18, "Hall A").ConfigureAwait(true);

        _spans.Of(Id(18)).Should().ContainSingle().Which.GetTagItem("yaf.correlation_id").Should().Be(s_correlation.ToString());
    }

    // 12 §1, §3: the correlation id is Internal and is set through YafActivity, so a host's redactor for Internal applies to it.
    [Fact]
    public async Task Span_CorrelationIdPassesTheRedactionPolicy()
    {
        _redactors = new PrefixingInternalRedactorProvider();
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(19, "Hall A").ConfigureAwait(true);

        _spans.Of(Id(19)).Should().ContainSingle().Which.GetTagItem("yaf.correlation_id").Should().Be($"redacted:{s_correlation}");
    }

    // As an envelope without a valid traceparent gets no link, one without a valid yafcorrelation gets no correlation id.
    [Fact]
    public async Task EnvelopeWithoutAValidCorrelationId_HasNoCorrelationTag()
    {
        await StartAsync().ConfigureAwait(true);
        var body = Encoding.UTF8.GetString(Body(20, "Hall A"));
        body.Should().Contain(s_correlation.ToString());

        var invalid = body.Replace(s_correlation.ToString(), "not-a-correlation-id", StringComparison.Ordinal);

        await Transport.DeliverAsync(Raw(20, SeatReleased, invalid), Ct).ConfigureAwait(true);

        _spans.Of(Id(20)).Should().ContainSingle().Which.TagObjects.Select(tag => tag.Key).Should().NotContain("yaf.correlation_id");
    }

    [Fact]
    public async Task Duration_IsRecordedByConsumerAndOutcome()
    {
        await StartAsync().ConfigureAwait(true);
        using var duration = Collect<double>(TelemetryCatalog.MessagingProcessDurationMetric);

        await DeliverAsync(3, "Hall A").ConfigureAwait(true);
        await DeliverAsync(4, "fail").ConfigureAwait(true);

        duration.GetMeasurementSnapshot().Select(m => ((string)m.Tags["consumer"]!, (string)m.Tags["outcome"]!)).Should().BeEquivalentTo(
        [
            ("tests.seat-watch", "handled"), ("tests.seat-count", "handled"),
            ("tests.seat-watch", "failed"), ("tests.seat-count", "handled"),
        ]);
        duration.GetMeasurementSnapshot().Should().OnlyContain(m => m.Value >= 0 && m.Tags.Count == 2);
    }

    // The second delivery of a message is a duplicate for each handler; a type without a handler is ignored; poison and an unreadable body
    // are dead-lettered, each with its reason. A reason is one of a fixed set: the text of a body that does not bind is no dimension. A type
    // the registry does not know is counted as unknown.
    [Fact]
    public async Task Duplicates_Ignored_DeadLettered_AreCounted()
    {
        await StartAsync().ConfigureAwait(true);
        using var duplicates = Collect<long>(TelemetryCatalog.InboxDuplicatesMetric);
        using var ignored = Collect<long>(TelemetryCatalog.MessagingIgnoredMetric);
        using var deadLettered = Collect<long>(TelemetryCatalog.MessagingDeadLetteredMetric);
        var unbound = Encoding.UTF8.GetString(Body(13, "Hall Z"));
        unbound.Should().Contain("\"Hall Z\"");

        await DeliverAsync(5, "Hall A").ConfigureAwait(true);
        await DeliverAsync(5, "Hall A", deliveryCount: 2).ConfigureAwait(true);
        await Transport.DeliverAsync(Raw(6, "conference.catalog.room-closed.v1", """{"type":"conference.catalog.room-closed.v1"}"""), Ct).ConfigureAwait(true);
        await DeliverAsync(7, "poison").ConfigureAwait(true);
        await Transport.DeliverAsync(Raw(8, SeatReleased, "not json"), Ct).ConfigureAwait(true);
        await Transport.DeliverAsync(Raw(13, SeatReleased, unbound.Replace("\"Hall Z\"", "{\"secret-key\":[1,2]}", StringComparison.Ordinal)), Ct)
            .ConfigureAwait(true);

        duplicates.GetMeasurementSnapshot().Select(m => ((string)m.Tags["consumer"]!, m.Value)).Should()
            .BeEquivalentTo([("tests.seat-watch", 1L), ("tests.seat-count", 1L)]);
        ignored.GetMeasurementSnapshot().Should().ContainSingle().Which.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["type"] = "unknown",
            ["reason"] = "no_handler",
        });
        deadLettered.GetMeasurementSnapshot().Select(m => ((string)m.Tags["type"]!, (string)m.Tags["reason"]!, m.Value)).Should().BeEquivalentTo(
        [
            (SeatReleased, MessagingErrors.Poison.Code, 1L),
            (SeatReleased, "malformed", 1L),
            (SeatReleased, "malformed", 1L),
        ]);
    }

    // 12 §2, §5 (plan 0029, T4): the type a message names is the sender's text; a type the registry does not know is counted as unknown,
    // ignored or dead-lettered.
    [Fact]
    public async Task TypeTheServiceDoesNotKnow_IsCountedAsUnknown()
    {
        await StartAsync().ConfigureAwait(true);
        using var ignored = Collect<long>(TelemetryCatalog.MessagingIgnoredMetric);
        using var deadLettered = Collect<long>(TelemetryCatalog.MessagingDeadLetteredMetric);
        const string Secret = "attendee-0001@example.test";

        await Transport.DeliverAsync(Raw(16, Secret, $$"""{"type":"{{Secret}}"}"""), Ct).ConfigureAwait(true);
        await Transport.DeliverAsync(Raw(17, Secret, "not json"), Ct).ConfigureAwait(true);

        ignored.GetMeasurementSnapshot().Should().ContainSingle().Which.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["type"] = "unknown",
            ["reason"] = "no_handler",
        });
        deadLettered.GetMeasurementSnapshot().Should().ContainSingle().Which.Tags.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["type"] = "unknown",
            ["reason"] = "malformed",
        });
        Logs.GetSnapshot().Should().NotContain(record => record.Message.Contains(Secret, StringComparison.Ordinal));
    }

    // 12 §4: a Failure or Unavailable result marks the span failed with the error's code; a conflict leaves the status unset.
    [Fact]
    public async Task FailureResult_MarksTheSpanFailedWithItsCode()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(14, "poison").ConfigureAwait(true);
        await DeliverAsync(15, "fail").ConfigureAwait(true);

        var poisoned = _spans.Of(Id(14)).Should().ContainSingle().Subject;
        (poisoned.Status, poisoned.GetTagItem("error.type")).Should().Be((ActivityStatusCode.Error, MessagingErrors.Poison.Code));
        var conflict = _spans.Of(Id(15)).Should().ContainSingle().Subject;
        (conflict.Status, conflict.GetTagItem("error.type")).Should().Be((ActivityStatusCode.Unset, (object?)null));
    }

    // The runtime's own record of a handler's exception (log 5011) is written in the handler's context, as a handler's records are.
    [Fact]
    public async Task LogScope_HasTheSystemPrincipalAndThePseudonymisedInitiator()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(9, "throw").ConfigureAwait(true);

        var record = Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.MessageHandlerFailed).Subject;
        var scope = record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>().Should().ContainSingle().Subject.ToDictionary();
        scope["yaf.principal"].Should().Be("system:consumer:tests.seat-watch");
        scope["yaf.initiator"].Should().Be($"user:{PseudonymisingRedactor.Pseudonym(s_user.ToString())}");
        scope["yaf.tenant_id"].Should().Be(s_tenant.ToString());
        scope["yaf.correlation_id"].Should().Be(s_correlation.ToString());
        scope["yaf.origin"].Should().Be("integration-event");
    }

    [Fact]
    public async Task ClearUserId_IsInNoLogRecord()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(10, "throw", ProducerTrace).ConfigureAwait(true);
        await DeliverAsync(11, "poison").ConfigureAwait(true);

        Logs.GetSnapshot().Should().Contain(record => record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>()
            .Any(scope => scope.Any(pair => pair.Key == "yaf.initiator")));
        LogAssert.ContainsNo(Logs, s_user.ToString());
        _spans.Of(Id(10)).Concat(_spans.Of(Id(11))).SelectMany(span => span.TagObjects).Select(tag => tag.Value?.ToString()).Should()
            .NotContain(value => value!.Contains(s_user.ToString(), StringComparison.Ordinal));
    }

    // 12 §1, §9 item 1: a record a scoped service writes as the handler's DI scope is disposed, such as a DbContext's, still carries the
    // envelope's correlation id: the execution context ends after the DI scope.
    [Fact]
    public async Task RecordWrittenWhileTheScopeDisposes_HoldsTheCorrelationScope()
    {
        _configure = services => services.AddScoped(provider => new LogsWhenDisposed(provider.GetRequiredService<ILogger<LogsWhenDisposed>>()))
            .AddScoped(provider => new WatchSeat(
                Touch(provider.GetRequiredService<LogsWhenDisposed>(), provider.GetRequiredService<HandlerRuns>()),
                provider.GetRequiredService<IExecutionContextAccessor>()));
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(21, "Hall A").ConfigureAwait(true);

        var record = Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == LogsWhenDisposed.EventId).Subject;
        record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>().SelectMany(scope => scope).Should()
            .Contain(KeyValuePair.Create("yaf.correlation_id", (object?)s_correlation.ToString()));
    }

    [Fact]
    public async Task EnvelopeWithoutTraceparent_HasNoLink()
    {
        await StartAsync().ConfigureAwait(true);

        await DeliverAsync(12, "Hall A").ConfigureAwait(true);

        _spans.Of(Id(12)).Should().ContainSingle().Which.Links.Should().BeEmpty();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HandlerRuns Touch(LogsWhenDisposed _, HandlerRuns runs) => runs;

    private CapturingTransport Transport => _host!.Services.GetRequiredKeyedService<CapturingTransport>(CapturingTransport.Key);

    private FakeLogCollector Logs => _host!.Services.GetFakeLogCollector();

    private static MessageId Id(int n) => MessageId.From(Guid.Parse($"0193b2c4-2323-7000-8000-0000000001{n:D2}"));

    private MetricCollector<T> Collect<T>(string instrument)
        where T : struct => new(_host!.Services.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), TelemetryCatalog.InfrastructureSource, instrument);

    // Hands the runtime the envelope of a seat release from the initiating user, as a broker would deliver it.
    private ValueTask<Settlement> DeliverAsync(int n, string room, string? traceParent = null, int deliveryCount = 1)
    {
        _spans.Watch(Id(n));
        return Transport.DeliverAsync(new IncomingMessage(Id(n).ToString(), SeatReleased, Body(n, room, traceParent), deliveryCount, DateTimeOffset.UnixEpoch), Ct);
    }

    private byte[] Body(int n, string room, string? traceParent = null)
    {
        var envelope = new Envelope(Id(n), "urn:yaf:conference:catalog", SeatReleased, new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero),
            s_tenant, s_correlation, new SeatReleasedV1(room))
        { Initiator = new PrincipalRef(PrincipalKind.User, s_user), TraceParent = traceParent };
        return new EnvelopeSerializer(_host!.Services.GetRequiredService<IntegrationEventRegistry>()).Write(envelope);
    }

    private IncomingMessage Raw(int n, string type, string body)
    {
        _spans.Watch(Id(n));
        return new IncomingMessage(Id(n).ToString(), type, Encoding.UTF8.GetBytes(body), 1, DateTimeOffset.UnixEpoch);
    }

    // A host of the service conference.registrations with the handlers of this assembly on the capturing transport, the in-memory inbox and
    // a redactor that pseudonymises personal values, as the HMAC redactor does.
    private async Task StartAsync()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)CapturingTransport.Key),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_redactors);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(new HandlerRuns()).AddSingleton<FakeUnitOfWork>()
            .AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider));
        builder.Services.AddScoped(provider => new WatchSeat(provider.GetRequiredService<HandlerRuns>(), provider.GetRequiredService<IExecutionContextAccessor>()))
            .AddScoped(provider => new CountSeat(provider.GetRequiredService<HandlerRuns>(), provider.GetRequiredService<IExecutionContextAccessor>()));
        builder.Services.AddKeyedSingleton(CapturingTransport.Key, new CapturingTransport())
            .AddKeyedSingleton<IMessageTransport>(CapturingTransport.Key, (provider, key) => provider.GetRequiredKeyedService<CapturingTransport>(key));
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ConsumerHost>().UseTransportFromConfiguration());
        _configure?.Invoke(builder.Services);
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // Collects the stopped spans of source YAF.Infrastructure.Messaging whose message id is one of this test's messages; the source is static,
    // so other tests' runtimes and relays use it at the same time.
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

        public List<Activity> Of(MessageId id)
        {
            lock (_stopped)
            {
                return [.. _stopped.Where(span => (string?)span.GetTagItem("messaging.message.id") == id.ToString())];
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    // A scoped service that writes one record as its DI scope disposes it, as a DbContext and its connection do.
    private sealed class LogsWhenDisposed(ILogger<LogsWhenDisposed> logger) : IAsyncDisposable
    {
        public const int EventId = 9101;

        private static readonly Action<ILogger, Exception?> s_disposed =
            LoggerMessage.Define(LogLevel.Information, new EventId(EventId, "Disposed"), "The scoped service was disposed.");

        public ValueTask DisposeAsync()
        {
            s_disposed(logger, null);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class PseudonymisingRedactorProvider : IRedactorProvider
    {
        private static readonly DataClassificationSet s_personal = new(YafTaxonomy.Personal);

        public Redactor GetRedactor(DataClassificationSet classifications) =>
            s_personal.Equals(classifications) ? new PseudonymisingRedactor() : NullRedactor.Instance;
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
        public override int GetRedactedLength(ReadOnlySpan<char> input) => $"redacted:{input}".Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var redacted = $"redacted:{source}";
            redacted.AsSpan().CopyTo(destination);
            return redacted.Length;
        }
    }

    private sealed class PseudonymisingRedactor : Redactor
    {
        public static string Pseudonym(string value) =>
            $"k1:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test-key:" + value)))[..16]}";

        public override int GetRedactedLength(ReadOnlySpan<char> input) => Pseudonym(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var pseudonym = Pseudonym(source.ToString());
            pseudonym.AsSpan().CopyTo(destination);
            return pseudonym.Length;
        }
    }
}
