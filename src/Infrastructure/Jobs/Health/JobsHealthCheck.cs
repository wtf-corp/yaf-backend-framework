using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Jobs.Health;

// Readiness of the jobs (12 §6, §9 item 4): degraded while a queue has a parked job, or its oldest due job has waited longer than
// Jobs:LagThreshold, as the runners last measured them. It reads no table: the runners measure under their standing elevation, which sees the
// rows of every tenant. Before the first measurement, and in a host without runners, it reports no backlog. Outside Development the result
// carries no description.
internal sealed class JobsHealthCheck(JobsBacklogMonitor monitor, IOptions<JobsOptions> options, TimeProvider time, bool development) : IHealthCheck
{
    internal const string Name = "yaf.jobs";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var backlogs = monitor.Last;
        var now = time.GetUtcNow();
        var parked = backlogs.Sum(backlog => backlog.Parked);
        var lag = backlogs.Select(backlog => backlog.Lag(now)).DefaultIfEmpty(TimeSpan.Zero).Max();
        return Task.FromResult(parked > 0 || lag > options.Value.LagThreshold
            ? HealthCheckResult.Degraded(development ? $"{parked} parked jobs; the oldest due job has waited {lag}." : null)
            : HealthCheckResult.Healthy());
    }
}
