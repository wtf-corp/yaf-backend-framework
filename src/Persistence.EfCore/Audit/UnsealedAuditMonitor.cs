using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Reports the audit rows committed and not yet sealed (<c>05</c> §7, Unsealed window; <c>12</c> §5, §6): the gauges
/// <c>yaf.audit.unsealed</c> (rows) and <c>yaf.audit.seal.lag</c> (age of the oldest, in seconds), and whether that age is past
/// <see cref="AuditOptions.SealLagThreshold"/>, which degrades readiness through <see cref="AuditHealthCheck"/>. Each time the oldest row
/// passes the threshold, <c>audit.seal_lag</c> is recorded once.
/// </summary>
/// <remarks>
/// A singleton that takes no scoped service: the <see cref="AuditSealerWorker{TContext}"/> measures after each pass, in its scope and its
/// standing cross-tenant elevation, and passes the context and the recorder of that scope. Until the first measurement, and after the run of
/// the worker has ended, it reports no backlog: only the holder of the sealer's lock reports one (<c>07</c> §4, amendment of 2026-12-17).
/// </remarks>
internal sealed class UnsealedAuditMonitor
{
    private readonly IOptions<AuditOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly Meter _meter;
    private long _unsealed;
    private long _oldestTicks;
    private int _lagging;

    public UnsealedAuditMonitor(IMeterFactory meterFactory, IOptions<AuditOptions> options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
        _meter = UnitOfWorkTelemetry.CreateMeter(meterFactory);
        _meter.CreateObservableGauge(
            TelemetryCatalog.AuditUnsealedMetric, () => Interlocked.Read(ref _unsealed), description: "Audit rows committed and not yet sealed.");
        _meter.CreateObservableGauge(
            TelemetryCatalog.AuditSealLagMetric, () => Lag().TotalSeconds, unit: "s", description: "Age of the oldest unsealed audit row.");
    }

    /// <summary>Gets whether the oldest unsealed row is older than <see cref="AuditOptions.SealLagThreshold"/>.</summary>
    public bool IsLagging => Lag() > _options.Value.SealLagThreshold;

    /// <summary>
    /// Counts the unsealed rows of <paramref name="context"/> and takes the time of the oldest; records <c>audit.seal_lag</c> when the
    /// oldest has passed the threshold since the last measurement.
    /// </summary>
    public async Task MeasureAsync(YafDbContext context, ISecurityEventRecorder recorder, CancellationToken ct)
    {
        if (!context.IsCrossTenant)
        {
            throw new InvalidOperationException("Unsealed audit rows are counted for every tenant: measure inside a cross-tenant elevation.");
        }

        var audit = (IAuditDbContext)context;
        var seals = audit.AuditSeals;
        var unsealed = audit.AuditRows.AsNoTracking()
            .Where(row => !seals.Any(seal => seal.AuditId == row.Id && seal.OccurredAt == row.OccurredAt));
        var count = await unsealed.LongCountAsync(ct).ConfigureAwait(false);
        var oldest = await unsealed.MinAsync(row => (DateTimeOffset?)row.OccurredAt, ct).ConfigureAwait(false);
        Interlocked.Exchange(ref _oldestTicks, oldest?.UtcTicks ?? 0);
        Interlocked.Exchange(ref _unsealed, count);

        var lagging = IsLagging;
        if (Interlocked.Exchange(ref _lagging, lagging ? 1 : 0) == 0 && lagging)
        {
            recorder.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.AuditSealLag,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Failure,
                Resource = context.GetType().Name,
            });
        }
    }

    /// <summary>Forgets the last measurement, so that an instance that no longer holds the sealer's lock reports no backlog.</summary>
    public void Reset()
    {
        Interlocked.Exchange(ref _oldestTicks, 0);
        Interlocked.Exchange(ref _unsealed, 0);
        Interlocked.Exchange(ref _lagging, 0);
    }

    // The age of the oldest unsealed row at the time of reading; zero when none was found.
    private TimeSpan Lag()
    {
        var oldest = Interlocked.Read(ref _oldestTicks);
        return oldest == 0 ? TimeSpan.Zero : TimeSpan.FromTicks(Math.Max(0, _timeProvider.GetUtcNow().UtcTicks - oldest));
    }
}
