namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>What <see cref="IOutboxStore.MeasureAsync"/> finds (06 §3.1, metrics): the unpublished rows, the parked ones among them and the
/// oldest one's creation, for <c>yaf.outbox.pending</c>, <c>yaf.outbox.lag</c> and readiness. Discarded rows count nowhere.</summary>
public sealed class OutboxBacklog
{
    /// <summary>Creates a measurement.</summary>
    /// <param name="pending">The rows neither published nor discarded, parked ones included.</param>
    /// <param name="parked">The parked rows that are not discarded.</param>
    /// <param name="oldestUnpublishedAt">When the oldest row neither published nor discarded was created; <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pending"/> or <paramref name="parked"/> is negative.</exception>
    public OutboxBacklog(int pending, int parked, DateTimeOffset? oldestUnpublishedAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pending);
        ArgumentOutOfRangeException.ThrowIfNegative(parked);
        Pending = pending;
        Parked = parked;
        OldestUnpublishedAt = oldestUnpublishedAt;
    }

    /// <summary>Gets the rows neither published nor discarded.</summary>
    public int Pending { get; }

    /// <summary>Gets the parked rows that are not discarded.</summary>
    public int Parked { get; }

    /// <summary>Gets when the oldest row neither published nor discarded was created; <see langword="null"/> for none.</summary>
    public DateTimeOffset? OldestUnpublishedAt { get; }

    /// <summary>Gets the age of the oldest row neither published nor discarded.</summary>
    /// <param name="now">The present time, from the host's <see cref="TimeProvider"/>.</param>
    /// <returns>The age; <see cref="TimeSpan.Zero"/> without such a row or when it is not older than <paramref name="now"/>.</returns>
    public TimeSpan Lag(DateTimeOffset now)
        => OldestUnpublishedAt is { } oldest && oldest < now ? now - oldest : TimeSpan.Zero;
}
