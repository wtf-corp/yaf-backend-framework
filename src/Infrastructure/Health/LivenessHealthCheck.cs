using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Infrastructure.Health;

// The only check tagged live (12 §6): no dependency, only the heartbeats. It writes no description or data, so the endpoint shows none.
internal sealed class LivenessHealthCheck(HeartbeatRegistry registry) : IHealthCheck
{
    internal const string Name = "yaf.liveness";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(registry.AnyStalled() ? new HealthCheckResult(context.Registration.FailureStatus) : HealthCheckResult.Healthy());
}
