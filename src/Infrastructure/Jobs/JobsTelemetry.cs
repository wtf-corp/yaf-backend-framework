using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using YAF.Application.Telemetry;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Jobs;

// The spans and instruments of jobs and cron (12 §4, §5; 07 §1.1, metrics; plan 0032, T26, T65), with the names of TelemetryCatalog. The span
// yaf.job {JobName} of one attempt is linked to the trace that scheduled the job, never its child (12 §4, async work), and carries the attempt
// and the correlation id (12 §1), the latter through YafActivity and so the host's redaction policy (12 §3). Duration, failed and parked are by queue and job name; pending and lag by queue, since the store measures a
// queue. The span yaf.cron {JobName} is one instance's attempt to trigger an occurrence; triggered and skipped are by job name. No tenant id,
// user id, value of the payload or value of the configuration is a dimension or an attribute.
internal sealed class JobsTelemetry
{
    private static readonly string? s_version = typeof(JobsTelemetry).Assembly.GetName().Version?.ToString();

    private static readonly ActivitySource s_source = new(new ActivitySourceOptions(TelemetryCatalog.InfrastructureJobsSource)
    {
        Version = s_version,
        TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
    });

    private readonly TimeProvider? _time;
    private readonly ConcurrentDictionary<string, JobBacklog> _backlogs = new(StringComparer.Ordinal);
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _parked;
    private readonly Counter<long> _cronTriggered;
    private readonly Counter<long> _cronSkipped;

    // The runners', with the backlog gauges of every queue.
    public JobsTelemetry(IMeterFactory meterFactory, TimeProvider time)
        : this(meterFactory)
    {
        _time = time;
        var meter = Meter(meterFactory);
        lock (meter)
        {
            meter.CreateObservableGauge(TelemetryCatalog.JobsPendingMetric, Pending, description: "Jobs pending, due or not, by queue.");
            meter.CreateObservableGauge(TelemetryCatalog.JobsLagMetric, Lag, unit: "s", description: "How long the oldest due job has waited.");
        }
    }

    // The execution's and the cron trigger's. The meter is the factory's, which owns it, gives every instance the same one and disposes it
    // with the host.
    // Each constructor creates its instruments under a lock on that meter: two built at once could each publish one (research 0035 §1).
    public JobsTelemetry(IMeterFactory meterFactory)
    {
        var meter = Meter(meterFactory);
        lock (meter)
        {
            _duration = meter.CreateHistogram<double>(TelemetryCatalog.JobsDurationMetric, unit: "s", description: "Time one attempt of a job took.");
            _failed = meter.CreateCounter<long>(TelemetryCatalog.JobsFailedMetric, description: "Failed attempts of a job.");
            _parked = meter.CreateCounter<long>(TelemetryCatalog.JobsParkedMetric, description: "Jobs parked after their last attempt.");
            _cronTriggered = meter.CreateCounter<long>(TelemetryCatalog.CronTriggeredMetric, description: "Cron occurrences triggered.");
            _cronSkipped = meter.CreateCounter<long>(TelemetryCatalog.CronSkippedMetric, description: "Cron occurrences recorded as skipped.");
        }
    }

    // Starts yaf.job {JobName} for one attempt; null when nobody listens. The link is the row's traceparent, when it is a valid one.
    public static Activity? StartJob(StoredJob job)
    {
        if (!s_source.HasListeners())
        {
            return null;
        }

        ActivityLink[] links = ActivityContext.TryParse(job.TraceParent, null, isRemote: true, out var scheduling) ? [new ActivityLink(scheduling)] : [];
        return s_source.StartActivity(
            ActivityKind.Internal,
            tags: [new("yaf.job.attempt", job.Attempts + 1)],
            links: links,
            name: $"{TelemetryCatalog.JobSpan} {job.Name}");
    }

    // Sets yaf.correlation_id on the job's span, the current activity, when there is one.
    public static void Correlate(Activity? activity, StoredJob job, YafActivity yafActivity)
    {
        if (activity is not null)
        {
            yafActivity.SetTag("yaf.correlation_id", job.CorrelationId.ToString(), YafTaxonomy.Internal);
        }
    }

    // Starts yaf.cron {JobName} for the occurrence whose job row this is; null when nobody listens.
    public static Activity? StartCron(StoredJob job, string scheduledFor) => s_source.HasListeners()
        ? s_source.StartActivity(
            ActivityKind.Internal,
            tags: [new("yaf.cron.scheduled_for", scheduledFor), new("yaf.correlation_id", job.CorrelationId.ToString())],
            name: $"{TelemetryCatalog.CronSpan} {job.Name}")
        : null;

    public void Ran(StoredJob job, TimeSpan elapsed) => _duration.Record(elapsed.TotalSeconds, Dimensions(job));

    public void Failed(StoredJob job) => _failed.Add(1, Dimensions(job));

    public void Parked(StoredJob job) => _parked.Add(1, Dimensions(job));

    public void CronTriggered(string jobName) => _cronTriggered.Add(1, new KeyValuePair<string, object?>("job_name", jobName));

    public void CronSkipped(string jobName, int count) => _cronSkipped.Add(count, new KeyValuePair<string, object?>("job_name", jobName));

    // What the store measured after a cycle; the gauges report nothing for a queue before its first measurement.
    public void Measured(string queue, JobBacklog backlog) => _backlogs[queue] = backlog;

    private static Meter Meter(IMeterFactory meterFactory) => meterFactory.Create(new MeterOptions(TelemetryCatalog.InfrastructureSource)
    {
        Version = s_version,
        TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl,
    });

    private static TagList Dimensions(StoredJob job) => new() { { "queue", job.Queue }, { "job_name", job.Name } };

    private IEnumerable<Measurement<long>> Pending() =>
        _backlogs.Select(pair => new Measurement<long>(pair.Value.Pending, new KeyValuePair<string, object?>("queue", pair.Key)));

    private IEnumerable<Measurement<double>> Lag() => _backlogs.Select(pair =>
        new Measurement<double>(pair.Value.Lag(_time!.GetUtcNow()).TotalSeconds, new KeyValuePair<string, object?>("queue", pair.Key)));
}
