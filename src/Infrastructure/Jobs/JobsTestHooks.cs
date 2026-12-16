using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Infrastructure.Jobs;

// What factory.Jobs and factory.Cron of YAF.Testing.Integration run a host's background work with (15 §3.2; ADR-0042; plan 0032, T37). It
// drives the started host's own JobRunner and CronTrigger, so a job is claimed, run and settled as in production. Each call throws in the
// Production environment.
internal sealed class JobsTestHooks(IServiceProvider services)
{
    /// <summary>Runs every due job of every queue, also the due jobs those jobs schedule, and waits until they have ended.</summary>
    /// <param name="ct">Cancels the wait; jobs that run go on.</param>
    /// <returns>How many runs ended during the call, failed ones included, whether the call or the host's runner claimed them. A job the
    /// runner had already finished before the call is not counted, nor is one another host runs.</returns>
    /// <exception cref="InvalidOperationException">The host is not started or is a migrator, or its environment is Production.</exception>
    /// <remarks>A failed job is due again after its backoff, so it is left for a later call once the clock has moved. Do not call it from a
    /// job's handler: it would wait for that job.</remarks>
    internal Task<int> RunDueAsync(CancellationToken ct) => Hosted<JobRunner>().RunDueAsync(ct);

    /// <summary>Triggers the cron job now, whatever its schedule and also when it is disabled, and runs it with every other due job, as
    /// <see cref="RunDueAsync"/> does, so the jobs it fans out have run too.</summary>
    /// <param name="name">The cron job's name.</param>
    /// <param name="ct">Cancels the wait; jobs that run go on.</param>
    /// <returns>A task that completes when the jobs have ended; a cron job that fails is settled as any job and does not throw here.</returns>
    /// <exception cref="InvalidOperationException">The host has no cron job of that name, or <see cref="RunDueAsync"/> throws.</exception>
    internal async Task TriggerAsync(string name, CancellationToken ct)
    {
        await Hosted<CronTrigger>().TriggerAsync(name, ct).ConfigureAwait(false);
        await RunDueAsync(ct).ConfigureAwait(false);
    }

    private T Hosted<T>()
        where T : IHostedService =>
        services.GetRequiredService<IHostEnvironment>().IsProduction()
            ? throw new InvalidOperationException("The test hooks of jobs and cron do not run in the Production environment.")
            : services.GetServices<IHostedService>().OfType<T>().Single();
}
