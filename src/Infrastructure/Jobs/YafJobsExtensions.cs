using Microsoft.Extensions.Hosting;

namespace YAF.Infrastructure.Jobs;

/// <summary>Registers background work: jobs and their handlers, and the settings of the runners and of cron (<c>07</c> §1, §3).</summary>
public static class YafJobsExtensions
{
    /// <summary>
    /// Registers background work: the sections <c>Jobs</c> and <c>Cron</c>, the runners' local wake-up as the default <see cref="IJobSignal"/>,
    /// which a provider may replace, the job handlers <paramref name="configure"/> names, and a hosted runner for each queue of
    /// <c>Jobs:Queues</c>. It also registers the cron trigger, the cron job <c>yaf.jobs.purge</c>, which removes old completed jobs and cron
    /// occurrences, and the <see cref="YAF.Application.Processes.IProcessRouter"/> of process managers. A host with a process manager also
    /// gets the jobs <c>yaf.process.timeout</c> and <c>yaf.process.send</c>. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The host needs an <see cref="IJobStore"/> and an <see cref="Cron.ICronOccurrenceStore"/>, such as through <c>UseJobs</c> of a
    /// persistence package. A host with a process manager also needs an <see cref="Processes.IProcessStateStore"/>, such as through
    /// <c>UseProcessState</c>. A migrator host runs no runner and no trigger, and needs none of these stores.
    /// </para>
    /// <para>The start fails, and its message names the cause, when:</para>
    /// <list type="bullet">
    /// <item><description>a store this host needs is not registered;</description></item>
    /// <item><description>
    /// the section <c>Jobs</c> or <c>Cron</c> is not valid, or a cron job has no schedule and is not disabled;
    /// </description></item>
    /// <item><description>
    /// a job or cron job that a package registers as a service is refused as by <see cref="YafJobsBuilder.AddHandlersFrom"/>;
    /// </description></item>
    /// <item><description>a job type has personal data, and the key ring of purpose <c>messaging</c> has no current key;</description></item>
    /// <item><description>
    /// a process manager's consumer name is over 184 characters, or its state or a timeout type has a classified member, a member whose
    /// content its declaration does not show, or a member that cannot be read back.
    /// </description></item>
    /// </list>
    /// </remarks>
    /// <param name="builder">The host's builder.</param>
    /// <param name="configure">Names the job handlers, and the store of a persistence package.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A job type or a handler is refused; see <see cref="YafJobsBuilder.AddHandlersFrom"/>.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafJobs(jobs => jobs
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;()
    ///     .UseJobs&lt;CatalogDbContext&gt;());
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddYafJobs(this IHostApplicationBuilder builder, Action<YafJobsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var registry = JobsRegistration.Add(builder.Services);
        configure(new YafJobsBuilder(builder.Services, registry));
        JobsRegistration.RequireKeyRing(builder.Services, registry);
        return builder;
    }
}
