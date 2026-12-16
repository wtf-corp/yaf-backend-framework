using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Processes;

namespace YAF.Persistence.EfCore.Processes;

/// <summary>Names the context that holds the state of the host's process managers (<c>04</c> §9).</summary>
public static class YafProcessPersistenceExtensions
{
    /// <summary>
    /// Keeps the state of the host's process managers in <typeparamref name="TContext"/>, the table <c>yaf_process_state</c>, by registering
    /// its <see cref="IProcessStateStore"/>: a process is read under a row lock and saved in the transaction of the unit of work that handles
    /// its message, so it commits or rolls back with the handler's changes. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A host keeps process state in the context its unit of work runs on: the first context registered with
    /// <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> or <c>AddYafPostgres</c>. Register it before calling
    /// <see cref="YafJobsExtensions.AddYafJobs"/>. The host fails at start, naming <see cref="IProcessStateLocks"/>, when no provider
    /// registered them, as when the context is registered with <c>AddYafDbContext</c> alone. A correlation key has at most 200 characters:
    /// creating a process with a longer one throws <see cref="ArgumentException"/>.
    /// </remarks>
    /// <typeparam name="TContext">The unit-of-work context; it implements <see cref="IProcessDbContext"/>.</typeparam>
    /// <param name="builder">The host's jobs builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="IProcessDbContext"/>, or it is not the unit-of-work context, also when no
    /// context is registered yet. The message names the context and, when there is one, the unit-of-work context.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafPostgres&lt;RegistrationsDbContext&gt;("registrations");
    /// builder.AddYafJobs(jobs => jobs
    ///     .UseJobs&lt;RegistrationsDbContext&gt;()
    ///     .UseProcessState&lt;RegistrationsDbContext&gt;()
    ///     .AddHandlersFrom&lt;ApplicationModule&gt;());
    /// </code>
    /// </example>
    public static YafJobsBuilder UseProcessState<TContext>(this YafJobsBuilder builder)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        ProcessPersistenceRegistration.Add<TContext>(builder.Services);
        return builder;
    }
}
