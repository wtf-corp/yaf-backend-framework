using Microsoft.EntityFrameworkCore;
using YAF.Application.Authorization;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// The cron job <c>yaf.idempotency.purge</c> (<c>04</c> §6; <c>05</c> §2; <c>07</c> §3): deletes the rows of <c>yaf_idempotency</c> whose
/// expiry has passed, of every tenant, inside a cross-tenant elevation of its own (reason <c>idempotency-purge</c>). <c>AddYafIdempotency</c>
/// registers it; it runs in a host that calls <c>AddYafJobs</c>, on its default schedule or that of <c>Cron:Jobs:yaf.idempotency.purge</c>.
/// </summary>
/// <remarks>
/// The delete runs in the cron job's unit of work and commits with it. A row whose expiry has passed already counts as absent to the store,
/// so a purge that runs late changes no answer. The delete takes no key lock and still cannot make a running command fail:
/// <see cref="EfIdempotencyStore"/> deletes the expired row of a key it claims and adds a new one, never updating a row the purge may delete.
/// When the command deleted the row first, the purge waits for its transaction, then passes over the row, or deletes it after a rollback.
/// </remarks>
[CronJob(Name, DefaultSchedule = DefaultSchedule)]
internal sealed class IdempotencyPurgeJob(YafDbContext db, ITenantElevation elevation, TimeProvider timeProvider) : ICronJob
{
    public const string Name = "yaf.idempotency.purge";
    public const string DefaultSchedule = "0 45 3 * * *";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var crossTenant = await elevation.CrossTenantAsync("idempotency-purge", ct).ConfigureAwait(false);
        await using (crossTenant.ConfigureAwait(false))
        {
            await db.Set<IdempotencyRow>().Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
