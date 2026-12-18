namespace YAF.Infrastructure.Workers;

/// <summary>Background work that at most one instance of a service is meant to run at a time, with another instance taking over when that one
/// stops (<c>07</c> §4). Use it sparingly: work on a schedule is a cron job, and work to do once is a job.</summary>
/// <remarks>
/// <para>The instances agree through the <see cref="IDistributedLock"/> of <see cref="Name"/>: only the holder is to run the worker.</para>
/// <para><b>The work tolerates a brief overlap.</b> At a takeover the previous holder may not have noticed yet that it lost the lock, so two
/// instances can run the worker for a short time. Write the work to be idempotent: a run that repeats or crosses another one does no
/// harm.</para>
/// <para>A worker is a singleton, registered with <see cref="YafSingletonWorkerExtensions.AddYafSingletonWorker{TWorker}"/>. It takes no scoped
/// service in its constructor; it opens a scope in <see cref="RunAsync"/>. Every instance builds it, also one that never holds the lock, so
/// its constructor does no work.</para>
/// </remarks>
public interface ISingletonWorker
{
    /// <summary>Gets the name of the worker and of its lock, such as <c>catalog.seat-sweeper</c>. All instances of the service share it, and it
    /// is unique among the service's workers; names are compared by case. It never changes while the process runs and holds no personal
    /// data.</summary>
    string Name { get; }

    /// <summary>Gets the pause between the end of one run and the start of the next on the instance that holds the lock; greater than zero. Runs
    /// on one instance therefore never overlap, and a long run delays the next one. It is not a schedule and not the length of the lock.</summary>
    TimeSpan Interval { get; }

    /// <summary>Does one run of the work. A run usually does the work once and returns, and the next one starts after <see cref="Interval"/>.
    /// A run may also last as long as the instance holds the lock, doing the work on a timer of its own until <paramref name="ct"/> is
    /// cancelled, when it keeps something open for its whole run that it should not open each time, such as a scope or an elevation; it then
    /// returns once the token is cancelled.</summary>
    /// <param name="ct">Cancelled when the instance stops or has lost the lock. Stop promptly and start nothing new: another instance may
    /// already be running the worker.</param>
    /// <returns>A task that ends with the run. An exception fails this run only and is no reason to give up the worker.</returns>
    ValueTask RunAsync(CancellationToken ct);
}
