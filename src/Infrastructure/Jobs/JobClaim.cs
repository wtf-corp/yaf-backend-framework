namespace YAF.Infrastructure.Jobs;

/// <summary>What a runner asks of <see cref="IJobStore.ClaimAsync"/> (07 §1.1): who holds the claimed rows, of which queue, how many at
/// most, and for how long before another runner may claim them again.</summary>
/// <param name="Holder">The runner, <c>job-runner:&lt;queue&gt;:&lt;instance&gt;</c>, written to <c>claimed_by</c>.</param>
/// <param name="Queue">The queue whose rows are claimed.</param>
/// <param name="BatchSize">The most rows to claim: the runner's free slots, at most <c>Jobs:BatchSize</c>.</param>
/// <param name="Duration">How long the claim holds; <c>Jobs:ClaimDuration</c>.</param>
public sealed record JobClaim(string Holder, string Queue, int BatchSize, TimeSpan Duration)
{
    /// <summary>Gets the runner that holds the claimed rows.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Holder { get; } = string.IsNullOrEmpty(Holder) ? throw new ArgumentException("A claim has a holder.", nameof(Holder)) : Holder;

    /// <summary>Gets the queue whose rows are claimed.</summary>
    /// <exception cref="ArgumentException">The value is <see langword="null"/> or empty.</exception>
    public string Queue { get; } = string.IsNullOrEmpty(Queue) ? throw new ArgumentException("A claim names its queue.", nameof(Queue)) : Queue;

    /// <summary>Gets the most rows to claim.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int BatchSize { get; } = BatchSize > 0 ? BatchSize : throw new ArgumentOutOfRangeException(nameof(BatchSize));

    /// <summary>Gets how long the claim holds.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public TimeSpan Duration { get; } = Duration > TimeSpan.Zero ? Duration : throw new ArgumentOutOfRangeException(nameof(Duration));
}
