using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Readiness of one context's re-encryption (<c>12</c> §6): degraded while the last pass of this instance left values that are not under
/// the current key of their ring, healthy otherwise.
/// </summary>
/// <remarks>
/// <para>
/// The check reads the count the last <see cref="IReEncryption.RunAsync"/> or <see cref="IReEncryption.CountRemainingAsync"/> of this
/// instance reported; it queries nothing itself, so a probe costs no scan and opens no cross-tenant elevation. An instance that has run no
/// pass yet reports healthy. It writes no description, exception or data.
/// </para>
/// </remarks>
internal sealed class ReEncryptionHealthCheck(Func<long> remaining) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Task.FromResult(remaining() > 0 ? new HealthCheckResult(context.Registration.FailureStatus) : HealthCheckResult.Healthy());
    }
}
