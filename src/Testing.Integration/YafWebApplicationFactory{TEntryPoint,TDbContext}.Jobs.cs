namespace YAF.Testing.Integration;

// factory.Jobs and factory.Cron (plan 0032, T59): the app's background work, run and read from a test.
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>
{
    private JobsOperations? _jobs;
    private CronOperations? _cron;

    /// <summary>Gets the operations that run the app's due jobs and list its pending and parked ones (15 §3.2).</summary>
    /// <remarks>Reading it starts the app.</remarks>
    /// <exception cref="InvalidOperationException">The app does not call <c>AddYafJobs</c>.</exception>
    /// <example>
    /// <code>
    /// await app.Jobs.RunDueAsync();
    /// </code>
    /// </example>
    public JobsOperations Jobs => _jobs ??= JobsOperations.For(Services);

    /// <summary>Gets the operations that run a cron job of the app by its name (15 §3.2).</summary>
    /// <remarks>Reading it starts the app.</remarks>
    /// <exception cref="InvalidOperationException">The app does not call <c>AddYafJobs</c>.</exception>
    /// <example>
    /// <code>
    /// await app.Cron.TriggerAsync("catalog.close-finished-sessions");
    /// </code>
    /// </example>
    public CronOperations Cron => _cron ??= CronOperations.For(Services);
}
