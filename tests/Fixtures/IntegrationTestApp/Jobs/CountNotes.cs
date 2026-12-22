using IntegrationTestApp.Notes;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Authorization;
using YAF.Application.Scheduling;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace IntegrationTestApp.Jobs;

// The cron job of the test app: finds the tenants that have notes and fans out one StoreNoteLater to each, so each of them then has one
// note more. Its schedule, 30 February, never occurs: it runs only when a test triggers it.
[CronJob(Name, DefaultSchedule = "0 0 30 2 *")]
internal sealed class CountNotes(TestAppContext db, ITenantElevation elevation) : ICronJob
{
    public const string Name = "testapp.count-notes";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        List<Guid> tenants;
        var everyTenant = await elevation.CrossTenantAsync("cron: find the tenants with notes", ct).ConfigureAwait(false);
        await using (everyTenant.ConfigureAwait(false))
        {
            tenants = await db.Set<NoteData>().Select(note => note.TenantId).Distinct().ToListAsync(ct).ConfigureAwait(false);
        }

        await ctx.ForEachTenantAsync(
            [.. tenants.Select(TenantId.From)],
            (_, jobs, _) =>
            {
                jobs.Schedule(new StoreNoteLater(NoteId.New()));
                return ValueTask.CompletedTask;
            },
            ct).ConfigureAwait(false);
        return Result.Success();
    }
}
