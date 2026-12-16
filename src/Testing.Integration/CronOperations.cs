using YAF.Infrastructure.Jobs;

namespace YAF.Testing.Integration;

/// <summary>
/// Runs a cron job of a host from a test, whatever its schedule (15 §3.2). <c>factory.Cron</c> gives it for the app of a
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}"/>.
/// </summary>
/// <example>
/// <code>
/// await app.Cron.TriggerAsync("catalog.close-finished-sessions");
/// // assert what the cron job and the jobs it scheduled did
/// </code>
/// </example>
public sealed class CronOperations
{
    private readonly JobsTestHooks _hooks;

    private CronOperations(JobsTestHooks hooks) => _hooks = hooks;

    // The operations for the host whose services these are. Throws for a host that does not call AddYafJobs.
    internal static CronOperations For(IServiceProvider hostServices) => new(JobsOperations.Hooks(hostServices));

    /// <summary>Runs the cron job named <paramref name="name"/> now, whatever its schedule and also when it is disabled, with every other due
    /// job, as <see cref="JobsOperations.RunDueAsync"/> does, and waits until they have ended: the jobs it fans out have run too.</summary>
    /// <param name="name">The cron job's name, as its <c>[CronJob]</c> gives it.</param>
    /// <param name="ct">Cancels the wait; jobs that run go on.</param>
    /// <returns>A task that completes when the jobs have ended. A cron job that fails does not throw here: it is tried again after its
    /// backoff, as any job.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The host has no cron job named <paramref name="name"/>, is not started, is a migrator or
    /// runs in the Production environment.</exception>
    /// <example>
    /// <code>
    /// await app.Cron.TriggerAsync("catalog.close-finished-sessions");
    /// </code>
    /// </example>
    public Task TriggerAsync(string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _hooks.TriggerAsync(name, ct);
    }
}
