using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging;

// The spans and instruments of integration messaging (12 §4, §5; 06 §3.1, metrics), with the names of TelemetryCatalog. The relay's span
// send {topic} is a producer span linked to the trace that wrote the row, never its child (12 §4, async work), with the envelope's correlation
// id as yaf.correlation_id, set through YafActivity and so the host's redaction policy (12 §1, §3). The counters are by event type
// and the gauges by context, the producing service: no tenant id, user id or other value of a row is a dimension or an attribute. The
// consumer runtime's span process {queue} is a consumer span linked to the producer's context from the envelope, with its correlation id
// as on send {topic}; its instruments are by consumer, outcome, type and reason, and only the relay's instance observes the backlog.
internal sealed class MessagingTelemetry
{
    private static readonly string? s_version = typeof(MessagingTelemetry).Assembly.GetName().Version?.ToString();

    private static readonly ActivitySource s_source = new(new ActivitySourceOptions(TelemetryCatalog.InfrastructureMessagingSource)
    {
        Version = s_version,
        TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
    });

    private readonly TimeProvider? _time;
    private readonly KeyValuePair<string, object?> _context;
    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _parked;
    private readonly Counter<long> _duplicates;
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _ignored;
    private readonly Counter<long> _deadLettered;
    private OutboxBacklog? _backlog;

    // The relay's, with the backlog gauges; context is the service whose topic the relay publishes to.
    public MessagingTelemetry(IMeterFactory meterFactory, TimeProvider time, string context)
        : this(meterFactory)
    {
        _time = time;
        _context = new("context", context);
        var meter = Meter(meterFactory);
        lock (meter)
        {
            meter.CreateObservableGauge(TelemetryCatalog.OutboxPendingMetric, Pending, description: "Outbox rows not yet published.");
            meter.CreateObservableGauge(TelemetryCatalog.OutboxLagMetric, Lag, unit: "s", description: "Age of the oldest unpublished outbox row.");
        }
    }

    // The consumer runtime's. The meter is the factory's, which owns it, gives every instance the same one and disposes it with the host.
    // Each constructor creates its instruments under a lock on that meter: two built at once could each publish one (research 0035 §1).
    public MessagingTelemetry(IMeterFactory meterFactory)
    {
        var meter = Meter(meterFactory);
        lock (meter)
        {
            _published = meter.CreateCounter<long>(TelemetryCatalog.OutboxPublishedMetric, description: "Integration events published from the outbox.");
            _failed = meter.CreateCounter<long>(TelemetryCatalog.OutboxFailedMetric, description: "Failed attempts to publish an outbox row.");
            _parked = meter.CreateCounter<long>(TelemetryCatalog.OutboxParkedMetric, description: "Outbox rows parked after their last attempt.");
            _duplicates = meter.CreateCounter<long>(TelemetryCatalog.InboxDuplicatesMetric, description: "Deliveries a handler had handled already.");
            _duration = meter.CreateHistogram<double>(
                TelemetryCatalog.MessagingProcessDurationMetric, unit: "s", description: "Time a handler took with a delivered message.");
            _ignored = meter.CreateCounter<long>(TelemetryCatalog.MessagingIgnoredMetric, description: "Messages acknowledged without a handler.");
            _deadLettered = meter.CreateCounter<long>(TelemetryCatalog.MessagingDeadLetteredMetric, description: "Messages the consumer dead-lettered.");
        }
    }

    // Starts send {topic} for one row; null when nobody listens. The link is the envelope's traceparent and yaf.correlation_id its
    // yafcorrelation, each when it has a valid one.
    public static Activity? StartSend(OutboxMessage row, string topic, string system, YafActivity yafActivity)
    {
        if (!s_source.HasListeners())
        {
            return null;
        }

        var (writing, correlation) = Read(Encoding.UTF8.GetBytes(row.Envelope));
        ActivityLink[] links = writing is { } context ? [new ActivityLink(context)] : [];
        var activity = s_source.StartActivity(
            ActivityKind.Producer,
            tags:
            [
                new(MessagingSemantics.System, system),
                new(MessagingSemantics.OperationName, MessagingSemantics.Send),
                new(MessagingSemantics.OperationType, MessagingSemantics.Send),
                new(MessagingSemantics.DestinationName, topic),
                new(MessagingSemantics.MessageId, row.Id.ToString()),
            ],
            links: links,
            name: $"{TelemetryCatalog.SendSpan} {topic}");
        if (activity is not null && correlation is { } id)
        {
            yafActivity.SetTag("yaf.correlation_id", id.ToString(), YafTaxonomy.Internal);
        }

        return activity;
    }

    // Starts process {queue} for one delivered message; null when nobody listens. The link is the envelope's traceparent and
    // yaf.correlation_id its yafcorrelation, each when it has a valid one; the body is read for them here, so a message the runtime ignores
    // or refuses has them too.
    public static Activity? StartProcess(IncomingMessage message, string queue, string system, YafActivity yafActivity)
    {
        if (!s_source.HasListeners())
        {
            return null;
        }

        var (producer, correlation) = Read(message.Body);
        ActivityLink[] links = producer is { } context ? [new ActivityLink(context)] : [];
        var activity = s_source.StartActivity(
            ActivityKind.Consumer,
            tags:
            [
                new(MessagingSemantics.System, system),
                new(MessagingSemantics.OperationName, MessagingSemantics.Process),
                new(MessagingSemantics.OperationType, MessagingSemantics.Process),
                new(MessagingSemantics.SubscriptionName, queue),
                new(MessagingSemantics.MessageId, message.Id),
                new(MessagingSemantics.DeliveryCount, message.DeliveryCount),
            ],
            links: links,
            name: $"{TelemetryCatalog.ProcessSpan} {queue}");
        if (activity is not null && correlation is { } id)
        {
            yafActivity.SetTag("yaf.correlation_id", id.ToString(), YafTaxonomy.Internal);
        }

        return activity;
    }

    // Marks the span failed with the exception's type only: its message may quote the envelope.
    public static void Failed(Activity? activity, Exception exception)
    {
        activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag(MessagingSemantics.ErrorType, exception.GetType().ToString());
    }

    // Marks the span failed with the code of a Failure or Unavailable result (12 §4).
    public static void Failed(Activity? activity, string errorCode)
    {
        activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag(MessagingSemantics.ErrorType, errorCode);
    }

    public void Published(string type) => _published.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Failed(string type) => _failed.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Parked(string type) => _parked.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Duplicate(string consumer) => _duplicates.Add(1, new KeyValuePair<string, object?>("consumer", consumer));

    public void Processed(string consumer, string outcome, TimeSpan elapsed) => _duration.Record(
        elapsed.TotalSeconds, new KeyValuePair<string, object?>("consumer", consumer), new KeyValuePair<string, object?>("outcome", outcome));

    public void Ignored(string type, string reason) =>
        _ignored.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("reason", reason));

    public void DeadLettered(string type, string reason) =>
        _deadLettered.Add(1, new KeyValuePair<string, object?>("type", type), new KeyValuePair<string, object?>("reason", reason));

    // What the store measured after a cycle; the gauges report nothing before the first measurement.
    public void Measured(OutboxBacklog backlog) => Volatile.Write(ref _backlog, backlog);

    // The envelope's trace context and correlation id, each null without a valid traceparent or yafcorrelation.
    private static (ActivityContext? Context, CorrelationId? Correlation) Read(ReadOnlyMemory<byte> envelope)
    {
        try
        {
            using var document = JsonDocument.Parse(envelope);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return default;
            }

            return (
                ActivityContext.TryParse(Text(root, "traceparent"), Text(root, "tracestate"), isRemote: true, out var context) ? context : null,
                CorrelationId.TryParse(Text(root, "yafcorrelation"), CultureInfo.InvariantCulture, out var correlation) ? correlation : null);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static Meter Meter(IMeterFactory meterFactory) => meterFactory.Create(new MeterOptions(TelemetryCatalog.InfrastructureSource)
    {
        Version = s_version,
        TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
    });

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private IEnumerable<Measurement<long>> Pending() =>
        Volatile.Read(ref _backlog) is { } backlog ? [new Measurement<long>(backlog.Pending, _context)] : [];

    private IEnumerable<Measurement<double>> Lag() => Volatile.Read(ref _backlog) is { } backlog && _time is not null
        ? [new Measurement<double>(backlog.Lag(_time.GetUtcNow()).TotalSeconds, _context)]
        : [];
}
