using YAF.Application.Authorization;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions;

/// <summary>
/// Closes the sessions that have ended, every 15 minutes unless <c>Cron:Jobs:catalog.close-finished-sessions</c> says otherwise (07 §3). A
/// cron job has no tenant and sees no session, so it lists the tenants with finished sessions inside a cross-tenant elevation, page by page,
/// and then schedules <see cref="CloseFinishedSessionsOfTenant"/> in each of them. The job carries a deduplication key, so a retried fan-out
/// adds no second job to a tenant whose job is still open: the fan-out is idempotent per tenant.
/// </summary>
#region cron-job
[CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
internal sealed class CloseFinishedSessions(ISessionReadModel sessions, ITenantElevation elevation, TimeProvider time) : ICronJob
{
    internal const int PageSize = 100;

    private static readonly JobOptions s_once = new(DeduplicationKey: "catalog.close-finished-sessions");

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var tenants = new List<TenantId>();
        var everyTenant = await elevation.CrossTenantAsync("cron: find the tenants with finished sessions", ct).ConfigureAwait(false);
        await using (everyTenant.ConfigureAwait(false))
        {
            IReadOnlyList<TenantId> page;
            do
            {
                page = await sessions.ListTenantsWithFinishedSessionsAsync(now, tenants.Count, PageSize, ct).ConfigureAwait(false);
                tenants.AddRange(page);
            }
            while (page.Count == PageSize);
        }

        await ctx.ForEachTenantAsync(
            tenants,
            static (_, jobs, _) =>
            {
                jobs.Schedule(new CloseFinishedSessionsOfTenant(), s_once);
                return ValueTask.CompletedTask;
            },
            ct).ConfigureAwait(false);
        return Result.Success();
    }
}
#endregion
