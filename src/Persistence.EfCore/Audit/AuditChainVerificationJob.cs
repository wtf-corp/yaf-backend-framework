using YAF.Application.Authorization;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// The cron job <c>yaf.audit.verify</c> (<c>05</c> §7; <c>07</c> §3): verifies every tenant's audit chain once through
/// <see cref="IAuditChainVerifier"/>, inside a cross-tenant elevation of its own (reason <c>audit-verification</c>). The audit feature
/// registers it; it runs in a host that calls <c>AddYafJobs</c>, on its default schedule or that of <c>Cron:Jobs:yaf.audit.verify</c>.
/// </summary>
/// <remarks>
/// A broken chain does not fail the run. The verifier has recorded <c>audit.chain_broken</c> for its tenant by then; a failure would roll back
/// the anchors of the intact chains and record the same break again on each retry.
/// </remarks>
[CronJob(CronJobName, DefaultSchedule = DefaultSchedule)]
internal sealed class AuditChainVerificationJob(IAuditChainVerifier verifier, ITenantElevation elevation) : ICronJob
{
    public const string CronJobName = "yaf.audit.verify";
    public const string DefaultSchedule = "0 17 * * * *";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var crossTenant = await elevation.CrossTenantAsync("audit-verification", ct).ConfigureAwait(false);
        await using (crossTenant.ConfigureAwait(false))
        {
            await verifier.VerifyAsync(ct).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
