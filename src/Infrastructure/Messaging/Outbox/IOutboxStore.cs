using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>The port through which the publisher writes and the relay reads <c>yaf_outbox</c> (06 §3, §3.1). The persistence package
/// implements it over the unit of work's context; a host has one. The relay calls every method but <see cref="Add"/> under its standing
/// elevation, so they act on the rows of every tenant.</summary>
public interface IOutboxStore
{
    /// <summary>Adds <paramref name="message"/> to the current unit of work; the row is written when it commits and not when it rolls back.</summary>
    /// <param name="message">The row, with its envelope fully formed.</param>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    void Add(OutboxMessage message);

    /// <summary>Claims due rows for <see cref="OutboxClaim.Holder"/> until now plus <see cref="OutboxClaim.Duration"/>: rows not published,
    /// parked or discarded, whose <c>not_before</c> has passed and whose earlier claim is absent or expired, in the order of their ids. It
    /// returns at most the first open row of each partition key: a row whose key has an earlier row neither published nor discarded is not
    /// claimed, unless that row is parked and its type is in <see cref="OutboxClaim.SkipAndContinueTypes"/>. Two concurrent claims never
    /// return the same row.</summary>
    /// <param name="claim">The holder, the batch size and the duration.</param>
    /// <param name="ct">Cancels the claim.</param>
    /// <returns>At most <see cref="OutboxClaim.BatchSize"/> rows, ordered by id; empty when none is due.</returns>
    ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct);

    /// <summary>Marks the row published now and clears its claim, after the transport confirmed it.</summary>
    /// <param name="id">The message id of the row.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct);

    /// <summary>Records a failed publish of the row and clears its claim; with <paramref name="park"/> the row is also parked now.</summary>
    /// <param name="id">The message id of the row.</param>
    /// <param name="attempts">The failed attempts so far, this one included.</param>
    /// <param name="notBefore">When the row may be claimed again.</param>
    /// <param name="lastError">What failed, without the envelope.</param>
    /// <param name="park">Whether the attempt limit is reached and the row is parked.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct);

    /// <summary>Clears the claims <paramref name="holder"/> holds, so another relay may claim the rows at once; others' claims stay.</summary>
    /// <param name="holder">The name of the relay instance, as in <see cref="OutboxClaim.Holder"/>.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct);

    /// <summary>Measures the rows not yet published.</summary>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The pending and parked rows and when the oldest was created.</returns>
    ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct);
}
