using Microsoft.Extensions.Hosting;

namespace YAF.Infrastructure.Jobs;

/// <summary>Registers background work: jobs and their handlers, and the settings of the runners and of cron (<c>07</c> §1, §3).</summary>
public static class YafJobsExtensions
{
    /// <summary>
    /// Registers background work: the sections <c>Jobs</c> and <c>Cron</c>, the runners' local wake-up as the default <see cref="IJobSignal"/>,
    /// which a provider may replace, and the job handlers <paramref name="configure"/> names. Calling it again registers nothing twice.
    /// </summary>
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
        var registry = JobsRegistration.Add(builder.Services);
        configure(new YafJobsBuilder(builder.Services, registry));
        JobsRegistration.RequireKeyRing(builder.Services, registry);
        return builder;
    }
}
