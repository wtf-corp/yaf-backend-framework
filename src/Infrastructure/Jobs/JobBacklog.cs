namespace YAF.Infrastructure.Jobs;

/// <summary>What <see cref="IJobStore.MeasureAsync"/> finds in one queue (07 §1.1, metrics), for <c>yaf.jobs.pending</c>,
/// <c>yaf.jobs.lag</c> and readiness.</summary>
/// <param name="Pending">The pending rows of the queue, due or not.</param>
/// <param name="Parked">The parked rows of the queue.</param>
/// <param name="OldestDueAt">The earliest <c>not_before</c> of a pending row that is due; <see langword="null"/> for none.</param>
public sealed record JobBacklog(int Pending, int Parked, DateTimeOffset? OldestDueAt)
{
    /// <summary>Gets how long the oldest due row has waited.</summary>
    /// <param name="now">The present time, from the host's <see cref="TimeProvider"/>.</param>
    /// <returns>The wait; <see cref="TimeSpan.Zero"/> without a due row or when it is not older than <paramref name="now"/>.</returns>
    public TimeSpan Lag(DateTimeOffset now)
        => OldestDueAt is { } oldest && oldest < now ? now - oldest : TimeSpan.Zero;
}
