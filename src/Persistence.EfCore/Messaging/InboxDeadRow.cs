using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// A row of <c>yaf_inbox_dead</c> (<c>06</c> §6): a message the consumer runtime dead-lettered on a transport without <c>DeadLetter</c>, with
/// the envelope as delivered and why. Mapped for a context that implements <see cref="IInboxDbContext"/>.
/// </summary>
/// <remarks>
/// The rows are tenant-owned, so the tenant filter and row-level security apply to them. A message without a readable tenant is stored with
/// the empty tenant id, which no tenant scope holds, so only an elevated scope sees it.
/// </remarks>
public sealed class InboxDeadRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the row's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>
    /// Gets or sets the consumer whose handler gave the message up, or the service's subscription when no handler was reached (column
    /// <c>consumer</c>, at most 200 characters).
    /// </summary>
    public string Consumer { get; set; } = string.Empty;

    /// <summary>Gets or sets the message id (column <c>message_id</c>); <see langword="null"/> when the envelope cannot be read.</summary>
    public Guid? MessageId { get; set; }

    /// <summary>
    /// Gets or sets the wire name of the event (column <c>type</c>, at most 200 characters); <see langword="null"/> when the envelope cannot be
    /// read.
    /// </summary>
    public string? Type { get; set; }

    /// <summary>
    /// Gets or sets why the message was dead-lettered, such as <c>Input.InvalidCharacters</c>, never a value of the payload (column
    /// <c>reason</c>, at most 1 000 characters).
    /// </summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the envelope as the transport delivered it, read as UTF-8 (column <c>envelope</c>, <c>text</c>, at most 1 MiB), not
    /// <c>jsonb</c> because it may not be JSON. It may name the initiator, a pseudonymous identifier of a person.
    /// </summary>
    public string Envelope { get; set; } = string.Empty;

    /// <summary>Gets or sets how often the message was delivered (column <c>delivery_count</c>).</summary>
    public int DeliveryCount { get; set; }

    /// <summary>Gets or sets when the message was dead-lettered (column <c>dead_at</c>).</summary>
    public DateTimeOffset DeadAt { get; set; }
}
