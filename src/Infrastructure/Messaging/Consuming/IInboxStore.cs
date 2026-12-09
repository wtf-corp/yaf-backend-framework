using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Consuming;

/// <summary>The port through which the consumer runtime records a handled message in <c>yaf_inbox</c> (06 §4 step 4). The persistence
/// package implements it over the unit of work's context.</summary>
public interface IInboxStore
{
    /// <summary>Records that <paramref name="consumer"/> handles <paramref name="messageId"/>, in the handler's unit of work: the row commits
    /// with the handler's effects and goes when they roll back. A duplicate does not abort the transaction.</summary>
    /// <param name="consumer">The consumer's stable name, from <c>[Consumer]</c>.</param>
    /// <param name="messageId">The message id, the envelope's <c>id</c>.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns><see langword="true"/> when the row is new; <see langword="false"/> when the consumer has handled the message already.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    ValueTask<bool> TryRecordAsync(string consumer, MessageId messageId, CancellationToken ct);
}
