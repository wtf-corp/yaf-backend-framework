using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>Names the context that holds the host's jobs (<c>07</c> §1).</summary>
public static class YafJobsPersistenceExtensions
{
    /// <summary>
    /// Keeps the host's jobs in <typeparamref name="TContext"/>, the table <c>yaf_jobs</c>: a scheduled job's row is written at once in the
    /// transaction of the unit of work that schedules it, by the database provider's <see cref="IJobStatements"/>, without flushing the
    /// handler's tracked changes; it commits with the unit of work, and a rollback leaves none. A second schedule with the deduplication key
    /// of a pending or running job of the same tenant and name writes nothing. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A host has its jobs in the context its unit of work runs on: the first context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> or <c>AddYafPostgres</c>. Register it before calling
    /// <see cref="YafJobsExtensions.AddYafJobs"/>. The host fails at start, naming <see cref="IJobStatements"/>, when no provider registered
    /// them, as when the context is registered with <c>AddYafDbContext</c> alone.
    /// </remarks>
    /// <typeparam name="TContext">The unit-of-work context; it implements <see cref="IJobsDbContext"/>.</typeparam>
    /// <param name="builder">The host's jobs builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="IJobsDbContext"/>, or it is not the unit-of-work context, also when no
    /// context is registered yet. The message names <typeparamref name="TContext"/>; only when it implements
    /// <see cref="IJobsDbContext"/> and another context is the unit-of-work context does it name that context too.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafPostgres&lt;CatalogDbContext&gt;("catalog");
    /// builder.AddYafJobs(jobs => jobs
    ///     .UseJobs&lt;CatalogDbContext&gt;()
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;());
    /// </code>
    /// </example>
    public static YafJobsBuilder UseJobs<TContext>(this YafJobsBuilder builder)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        JobsPersistenceRegistration.Add<TContext>(builder.Services);
        return builder;
    }
}
