using YAF.Application.Authorization;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Protection;

// The cron job yaf.reencrypt (07 §3; plan 0032, Q7, T56): each occurrence schedules one ReEncryptionJob of queue maintenance. The job has no
// tenant, so it is scheduled inside an elevation, opened for that alone. A pending or running one holds the deduplication key, and the
// occurrence then schedules none. The job's own timeout keeps Yaf:Pipeline:DefaultTimeout, meant for requests, from cancelling a long pass,
// which would count as a failed attempt.
[CronJob(Name, DefaultSchedule = DefaultSchedule)]
internal sealed class ReEncryptionCron(IJobScheduler jobs, ITenantElevation elevation) : ICronJob
{
    public const string Name = "yaf.reencrypt";
    public const string DefaultSchedule = "0 30 2 * * *";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        var elevated = await elevation.CrossTenantAsync("schedule re-encryption", ct).ConfigureAwait(false);
        await using (elevated.ConfigureAwait(false))
        {
            jobs.Schedule(new ReEncryptionJob(), new JobOptions(Queue: "maintenance", DeduplicationKey: Name, Timeout: TimeSpan.FromDays(1)));
        }

        return Result.Success();
    }
}
