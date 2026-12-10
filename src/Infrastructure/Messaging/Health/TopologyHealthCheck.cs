using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Infrastructure.Messaging.Health;

// Startup of messaging (12 §6, "topology validated"): healthy once TopologyStartup has checked or provisioned the topology, or was told to
// do neither. The check at start is the work; the broker is not asked again on each probe. Outside Development the result carries no
// description.
internal sealed class TopologyHealthCheck(TopologyStartup startup, bool development) : IHealthCheck
{
    internal const string Name = "yaf.messaging.topology";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(startup.IsComplete
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus, development ? "The topology has not been checked yet." : null));
    }
}
