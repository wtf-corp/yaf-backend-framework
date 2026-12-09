using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Application.Messaging;

/// <summary>
/// Lets an operator act on a parked outbox row (<c>06</c> §3.1): a row the relay set aside after <c>Outbox:MaxAttempts</c> failed attempts.
/// By default a parked row blocks the later rows of its partition key and keeps readiness degraded until it is released or discarded.
/// </summary>
/// <remarks>
/// It acts on the rows the caller's context can see: row-level security decides, and an operator who works across tenants uses the
/// elevation. The persistence package registers the implementation with the outbox.
/// </remarks>
public interface IOutboxAdmin
{
    /// <summary>Releases a parked row: the relay retries it from attempt 0.</summary>
    /// <param name="messageId">The id of the message, which is the id of its row.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success, or <see cref="OutboxErrors.NotFound"/> when no visible row has the id, or <see cref="OutboxErrors.NotParked"/> when the row is
    /// not parked.
    /// </returns>
    ValueTask<Result> ReleaseAsync(MessageId messageId, CancellationToken ct);

    /// <summary>
    /// Discards a parked row: it is marked as never published (<c>discarded_at</c>), stays as evidence until its retention, no longer blocks its
    /// partition key and no longer degrades readiness. The security event <c>outbox.discarded</c> records the actor and the reason.
    /// </summary>
    /// <param name="messageId">The id of the message, which is the id of its row.</param>
    /// <param name="reason">Why the operator discards the message; not blank.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success, or <see cref="OutboxErrors.NotFound"/> when no visible row has the id, or <see cref="OutboxErrors.NotParked"/> when the row is
    /// not parked.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is null, empty or white space.</exception>
    ValueTask<Result> DiscardAsync(MessageId messageId, string reason, CancellationToken ct);
}
