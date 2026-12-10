using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text.Json;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging;

// The spans and instruments of integration messaging (12 §4, §5; 06 §3.1, metrics), with the names of TelemetryCatalog. The relay's span
// send {topic} is a producer span linked to the trace that wrote the row, never its child (12 §4, async work). The counters are by event type
// and the gauges by context, the producing service: no tenant id, user id or other value of a row is a dimension or an attribute.
internal sealed class MessagingTelemetry
{
    private static readonly string? s_version = typeof(MessagingTelemetry).Assembly.GetName().Version?.ToString();

    private static readonly ActivitySource s_source = new(new ActivitySourceOptions(TelemetryCatalog.InfrastructureMessagingSource)
    {
        Version = s_version,
        TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
    });

    private readonly TimeProvider _time;
    private readonly KeyValuePair<string, object?> _context;
    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _parked;
    private OutboxBacklog? _backlog;

    // The meter is the factory's, which owns it and disposes it with the host; context is the service whose topic the relay publishes to.
    public MessagingTelemetry(IMeterFactory meterFactory, TimeProvider time, string context)
    {
        _time = time;
        _context = new("context", context);
        var meter = meterFactory.Create(new MeterOptions(TelemetryCatalog.InfrastructureSource)
        {
            Version = s_version,
            TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
        });
        _published = meter.CreateCounter<long>(TelemetryCatalog.OutboxPublishedMetric, description: "Integration events published from the outbox.");
        _failed = meter.CreateCounter<long>(TelemetryCatalog.OutboxFailedMetric, description: "Failed attempts to publish an outbox row.");
        _parked = meter.CreateCounter<long>(TelemetryCatalog.OutboxParkedMetric, description: "Outbox rows parked after their last attempt.");
        meter.CreateObservableGauge(TelemetryCatalog.OutboxPendingMetric, Pending, description: "Outbox rows not yet published.");
        meter.CreateObservableGauge(TelemetryCatalog.OutboxLagMetric, Lag, unit: "s", description: "Age of the oldest unpublished outbox row.");
    }

    // Starts send {topic} for one row; null when nobody listens. The link is the envelope's traceparent, when it has a valid one.
    public static Activity? StartSend(OutboxMessage row, string topic, string system)
    {
        if (!s_source.HasListeners())
        {
            return null;
        }

        ActivityLink[] links = WritingContext(row.Envelope) is { } writing ? [new ActivityLink(writing)] : [];
        return s_source.StartActivity(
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
    }

    // Marks the span failed with the exception's type only: its message may quote the envelope.
    public static void Failed(Activity? activity, Exception exception)
    {
        activity?.SetStatus(ActivityStatusCode.Error);
        activity?.SetTag(MessagingSemantics.ErrorType, exception.GetType().ToString());
    }

    public void Published(string type) => _published.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Failed(string type) => _failed.Add(1, new KeyValuePair<string, object?>("type", type));

    public void Parked(string type) => _parked.Add(1, new KeyValuePair<string, object?>("type", type));

    // What the store measured after a cycle; the gauges report nothing before the first measurement.
    public void Measured(OutboxBacklog backlog) => Volatile.Write(ref _backlog, backlog);

    // The trace context the publisher wrote into the envelope; null without a valid traceparent.
    private static ActivityContext? WritingContext(string envelope)
    {
        try
        {
            using var document = JsonDocument.Parse(envelope);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && ActivityContext.TryParse(Text(root, "traceparent"), Text(root, "tracestate"), isRemote: true, out var context)
                ? context
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private IEnumerable<Measurement<long>> Pending() =>
        Volatile.Read(ref _backlog) is { } backlog ? [new Measurement<long>(backlog.Pending, _context)] : [];

    private IEnumerable<Measurement<double>> Lag() =>
        Volatile.Read(ref _backlog) is { } backlog ? [new Measurement<double>(backlog.Lag(_time.GetUtcNow()).TotalSeconds, _context)] : [];
}
