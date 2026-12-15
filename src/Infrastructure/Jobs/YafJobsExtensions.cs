using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Infrastructure.Jobs;

/// <summary>Registers background work: jobs and their handlers, and the settings of the runners and of cron (<c>07</c> §1, §3).</summary>
public static class YafJobsExtensions
{
    /// <summary>
    /// Registers background work for the host: <see cref="JobsOptions"/> and <see cref="CronOptions"/> through
    /// <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the sections <c>Jobs</c> and <c>Cron</c> (<c>Cron</c>
    /// reloadable), the local wake-up of the runners as the default <see cref="IJobSignal"/>, and the job handlers that
    /// <paramref name="configure"/> names. Calling it again registers nothing twice; the handlers of every call are kept.
    /// </summary>
    /// <remarks>
    /// A host that does not call it has no job runner and no cron trigger. No key of <c>Jobs</c> or <c>Cron</c> is required, so a migrator
    /// host needs none. A provider package may register an <see cref="IJobSignal"/> of its own, which replaces the default one.
    /// </remarks>
    /// <param name="builder">The host's builder.</param>
    /// <param name="configure">Names the job handlers, and the store of a persistence package.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A job type or a handler is refused; see <see cref="YafJobsBuilder.AddHandlersFrom"/>.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafJobs(jobs => jobs
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;());
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddYafJobs(this IHostApplicationBuilder builder, Action<YafJobsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        configure(new YafJobsBuilder(builder.Services, JobsRegistration.Add(builder.Services)));
        return builder;
    }
}
