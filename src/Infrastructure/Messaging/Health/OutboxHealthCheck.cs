using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging.Health;

// Readiness of the outbox (12 §6; 06 §3.1 step 4): degraded while a parked row is neither released nor discarded, or the oldest open row is
// older than Outbox:LagThreshold, as the relay last measured them. It reads no table: the relay measures under its standing elevation, which
// sees the rows of every tenant. Before the first measurement, and in a host without a relay, it reports no backlog. Outside Development the
// result carries no description.
internal sealed class OutboxHealthCheck(OutboxBacklogMonitor monitor, IOptions<OutboxOptions> options, TimeProvider time, bool development)
    : IHealthCheck
{
    internal const string Name = "yaf.messaging.outbox";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (monitor.Last is not { } backlog)
        {
            return Task.FromResult(HealthCheckResult.Healthy());
        }

        var lag = backlog.Lag(time.GetUtcNow());
        return Task.FromResult(backlog.Parked > 0 || lag > options.Value.LagThreshold
            ? HealthCheckResult.Degraded(development ? $"{backlog.Parked} parked outbox rows; the oldest open row is {lag} old." : null)
            : HealthCheckResult.Healthy());
    }
}

// The outbox backlog the relay measured last, one per host: the relay records each measurement and OutboxHealthCheck reads it.
internal sealed class OutboxBacklogMonitor
{
    private OutboxBacklog? _last;

    public OutboxBacklog? Last => Volatile.Read(ref _last);

    public void Record(OutboxBacklog backlog) => Volatile.Write(ref _last, backlog);
}
