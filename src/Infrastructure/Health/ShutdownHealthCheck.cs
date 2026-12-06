using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;

namespace YAF.Infrastructure.Health;

// Tagged ready (12 §6): unhealthy once the host is stopping, so the instance leaves the load balancer before it goes away. It writes no
// description or data, so the endpoint shows none.
internal sealed class ShutdownHealthCheck(IHostApplicationLifetime lifetime) : IHealthCheck
{
    internal const string Name = "yaf.shutdown";

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(lifetime.ApplicationStopping.IsCancellationRequested
            ? new HealthCheckResult(context.Registration.FailureStatus)
            : HealthCheckResult.Healthy());
}
