using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Persistence.EfCore.Audit;

// Readiness of the audit trail (12 §6): degraded while the oldest unsealed audit row is older than Audit:SealLagThreshold, as the
// UnsealedAuditMonitor last measured it. It reads no table and writes no description, exception or data, as the database checks.
internal sealed class AuditHealthCheck(UnsealedAuditMonitor monitor) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(monitor.IsLagging ? HealthCheckResult.Degraded() : HealthCheckResult.Healthy());
}
