namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>What the relay asks of <see cref="IOutboxStore.ClaimAsync"/> (06 §3.1 step 1): who holds the claimed rows, how many at most, and
/// for how long before another relay may claim them again.</summary>
public sealed class OutboxClaim
{
    /// <summary>Creates a claim.</summary>
    /// <param name="holder">The name of the relay instance, written to <c>claimed_by</c>.</param>
    /// <param name="batchSize">The most rows to claim; <c>Outbox:BatchSize</c>.</param>
    /// <param name="duration">How long the claim holds; <c>Outbox:ClaimDuration</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="holder"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="batchSize"/> or <paramref name="duration"/> is not positive.</exception>
    public OutboxClaim(string holder, int batchSize, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrEmpty(holder);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        Holder = holder;
        BatchSize = batchSize;
        Duration = duration;
    }

    /// <summary>Gets the name of the relay instance that holds the claimed rows.</summary>
    public string Holder { get; }

    /// <summary>Gets the most rows to claim.</summary>
    public int BatchSize { get; }

    /// <summary>Gets how long the claim holds.</summary>
    public TimeSpan Duration { get; }

    /// <summary>Gets the wire names of the event types whose parked rows do not block later rows of their partition key
    /// (<c>OnParked.SkipAndContinue</c>, from the attribute or <c>Outbox:OnParked:&lt;type&gt;</c>); empty by default.</summary>
    public IReadOnlySet<string> SkipAndContinueTypes { get; init; } = new HashSet<string>();
}
