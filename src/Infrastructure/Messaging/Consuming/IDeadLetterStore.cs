namespace YAF.Infrastructure.Messaging.Consuming;

/// <summary>The port through which the consumer runtime keeps a dead-lettered message in <c>yaf_inbox_dead</c> when the transport has no
/// <c>DeadLetter</c> capability (06 §6). The persistence package implements it.</summary>
public interface IDeadLetterStore
{
    /// <summary>Stores <paramref name="message"/> in a transaction of its own, in the scope it is called in: a message with a tenant in a scope
    /// of that tenant; one without (<see cref="DeadLetteredMessage.TenantId"/> <see langword="null"/>) with the empty tenant id, which only an
    /// elevated scope may write. The store elevates nothing.</summary>
    /// <param name="message">The message and why it was dead-lettered.</param>
    /// <param name="ct">Cancels the write.</param>
    ValueTask AddAsync(DeadLetteredMessage message, CancellationToken ct);
}
