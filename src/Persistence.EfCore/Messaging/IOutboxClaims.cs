using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Claims due rows of <c>yaf_outbox</c> for a relay (<c>06</c> §3.1 step 1), so that two relays never claim the same row and the rows of a
/// partition key are published in order.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore.PostgreSql</c> for a context that implements <see cref="IOutboxDbContext"/>, with one statement
/// that locks with <c>FOR UPDATE SKIP LOCKED</c>. It reads and writes through the scope's outbox context, in a transaction of its own, and sees
/// the rows the scope may see: the relay calls it under its standing elevation, so it claims the rows of every tenant.
/// </remarks>
public interface IOutboxClaims
{
    /// <summary>
    /// Claims for <see cref="OutboxClaim.Holder"/>, until now plus <see cref="OutboxClaim.Duration"/>, the rows that are not published, parked
    /// or discarded, whose <c>not_before</c> has passed and whose earlier claim is absent or expired, in the order of their ids. A row whose
    /// partition key has an earlier row neither published nor discarded is not claimed, unless that row is parked and its type is in
    /// <see cref="OutboxClaim.SkipAndContinueTypes"/>.
    /// </summary>
    /// <param name="claim">The holder, the batch size, the duration and the types whose parked rows do not block.</param>
    /// <param name="ct">Cancels the claim.</param>
    /// <returns>At most <see cref="OutboxClaim.BatchSize"/> claimed rows, ordered by id; empty when none is due.</returns>
    Task<IReadOnlyList<OutboxRow>> ClaimAsync(OutboxClaim claim, CancellationToken ct);
}
