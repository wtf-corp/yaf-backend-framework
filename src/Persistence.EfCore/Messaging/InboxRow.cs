using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// A row of <c>yaf_inbox</c> (<c>06</c> §4): a consumer has handled a message. Mapped for a context that implements
/// <see cref="IInboxDbContext"/>. Its key, <c>(consumer, message_id)</c>, makes a second delivery of the same message to the same consumer a
/// duplicate.
/// </summary>
/// <remarks>The rows are tenant-owned, so the tenant filter and row-level security apply to them.</remarks>
public sealed class InboxRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the consumer's stable name, from <c>[Consumer]</c> (column <c>consumer</c>, at most 200 characters).</summary>
    public string Consumer { get; set; } = string.Empty;

    /// <summary>Gets or sets the message id, the envelope's <c>id</c> (column <c>message_id</c>).</summary>
    public Guid MessageId { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets when the consumer handled the message (column <c>handled_at</c>).</summary>
    public DateTimeOffset HandledAt { get; set; }
}
