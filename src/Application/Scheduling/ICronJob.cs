using YAF.Core.Results;

namespace YAF.Application.Scheduling;

/// <summary>
/// A job run on a schedule (<c>07</c> §3). The type carries a <see cref="CronJobAttribute"/>; its schedule is
/// <c>Cron:Jobs:&lt;name&gt;</c> or the attribute's default. Each occurrence is triggered once across all instances and runs as a job
/// of queue <c>cron</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A cron job has no tenant.</b> It runs as <c>Principal.System("cron:&lt;name&gt;")</c>, so tenant-owned data is invisible to it
/// unless it elevates. Work on tenant data fans out: list the tenants under an elevation, then call
/// <see cref="CronContext.ForEachTenantAsync"/> to schedule an ordinary job in each tenant.
/// </para>
/// <para>A cron job is short and idempotent: an occurrence may run more than once. Long work is a job it schedules.</para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// [CronJob("catalog.close-finished-sessions", DefaultSchedule = "0 */15 * * * *")]
/// internal sealed class CloseFinishedSessions(ISessionReadModel sessions, ITenantElevation elevation, TimeProvider time) : ICronJob
/// {
///     public async ValueTask&lt;Result&gt; ExecuteAsync(CronContext ctx, CancellationToken ct)
///     {
///         IReadOnlyList&lt;TenantId&gt; tenants;
///         await using (await elevation.CrossTenantAsync("cron: find tenants with finished sessions", ct))
///             tenants = await sessions.TenantsWithFinishedSessionsAsync(time.GetUtcNow(), ct);
///
///         await ctx.ForEachTenantAsync(tenants, (tenant, scheduler, _) =>
///         {
///             scheduler.Schedule(new CloseFinishedSessionsForTenant());
///             return ValueTask.CompletedTask;
///         }, ct);
///         return Result.Success();
///     }
/// }
/// </code>
/// </example>
public interface ICronJob
{
    /// <summary>Runs one occurrence of the cron job.</summary>
    /// <param name="ctx">The cron job's name, the occurrence and the tenant fan-out.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which completes the occurrence's job; or the errors that roll its work back, after which it is tried again.</returns>
    ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
}
