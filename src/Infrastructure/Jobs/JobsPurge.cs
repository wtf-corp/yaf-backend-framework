using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Scheduling;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Infrastructure.Jobs;

// The cron job yaf.jobs.purge (07 §1.1, Jobs:Retention; §3; plan 0032, Q7 and T31), which AddYafJobs registers. It removes the succeeded and
// failed jobs completed before now minus Jobs:Retention, and the cron occurrences recorded before the same instant except the latest of each
// cron job; pending, running and parked jobs stay. The rows belong to every tenant and to none, so both stores run inside one elevation,
// opened for this alone. It is opened in a DI scope of its own, with the cron job's actor and correlation id: the cron job's scope holds its
// unit of work's transaction, and each purge is a transaction of the store's own.
[CronJob(Name, DefaultSchedule = DefaultSchedule)]
internal sealed class JobsPurge(
    IServiceScopeFactory scopes, IExecutionContextAccessor accessor, IOptions<JobsOptions> options, TimeProvider time) : ICronJob
{
    public const string Name = "yaf.jobs.purge";
    public const string DefaultSchedule = "0 15 3 * * *";

    public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
    {
        // A retention that reaches back before the first instant, which the option allows, removes nothing.
        var now = time.GetUtcNow();
        var retention = options.Value.Retention;
        var before = retention < now - DateTimeOffset.MinValue ? now - retention : DateTimeOffset.MinValue;

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            var seed = new ExecutionContextSeed(null, CronExecution.Actor(Name), null, accessor.Current.CorrelationId, CronExecution.Origin);
            using (provider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var elevation = await provider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Name, ct).ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    await provider.GetRequiredService<IJobStore>().PurgeAsync(before, ct).ConfigureAwait(false);
                    await provider.GetRequiredService<ICronOccurrenceStore>().PurgeAsync(before, ct).ConfigureAwait(false);
                }
            }
        }

        return Result.Success();
    }
}
