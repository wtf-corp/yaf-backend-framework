using YAF.Application.Authorization;
using YAF.Application.Pipeline;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// The cron job <c>yaf.audit.verify</c> (<c>05</c> §7; <c>07</c> §3): verifies every tenant's audit chain once through
/// <see cref="IAuditChainVerifier"/>, inside a cross-tenant elevation of its own (reason <c>audit-verification</c>). The audit feature
/// registers it; it runs in a host that calls <c>AddYafJobs</c>, on its default schedule or that of <c>Cron:Jobs:yaf.audit.verify</c>.
/// </summary>
/// <remarks>
/// <para>
/// A broken chain does not fail the run. The verifier has recorded <c>audit.chain_broken</c> for its tenant by then, and has written the anchors
/// of the intact chains after verifying every tenant; a failure would roll those anchors back and record the same break again on each retry.
/// </para>
/// <para>
/// Its limit is its own, 50 minutes, so that <c>Yaf:Pipeline:DefaultTimeout</c> does not cancel a long verification (owner's decisions of
/// 2026-12-16 and 2026-12-17 on #1746); no key changes it.
/// </para>
/// </remarks>
[CronJob(CronJobName, DefaultSchedule = DefaultSchedule)]
[Timeout(3000)]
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
