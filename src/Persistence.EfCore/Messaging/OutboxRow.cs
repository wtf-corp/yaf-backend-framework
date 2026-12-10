using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// A row of <c>yaf_outbox</c> (<c>06</c> §3): the fully formed envelope of one integration message, with the state of its publication. Mapped
/// for a context that implements <see cref="IOutboxDbContext"/>.
/// </summary>
/// <remarks>
/// The rows are tenant-owned, so the tenant filter and row-level security apply to them; the relay reads the rows of every tenant under its
/// standing elevation. A row is open while <see cref="PublishedAt"/> and <see cref="DiscardedAt"/> are not set.
/// </remarks>
public sealed class OutboxRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the message id (UUIDv7), the envelope's <c>id</c> and the row's key (column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the wire name of the integration event, the envelope's <c>type</c> (column <c>type</c>, at most 200 characters).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the key whose messages are published in order (column <c>partition_key</c>, at most 200 characters);
    /// <see langword="null"/> when the order does not matter.
    /// </summary>
    public string? PartitionKey { get; set; }

    /// <summary>
    /// Gets or sets the CloudEvents envelope as JSON (column <c>envelope</c>, <c>jsonb</c>), its <c>data</c> protected when the event has
    /// classified members. It names the initiator, a pseudonymous identifier of a person.
    /// </summary>
    public string Envelope { get; set; } = "{}";

    /// <summary>Gets or sets when the application published the message (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets the time before which the row is not claimed (column <c>not_before</c>).</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>Gets or sets how often publishing the row has failed (column <c>attempts</c>).</summary>
    public int Attempts { get; set; }

    /// <summary>
    /// Gets or sets what failed last, the exception's type and message without the envelope (column <c>last_error</c>, at most 1 000
    /// characters); <see langword="null"/> before a failure.
    /// </summary>
    public string? LastError { get; set; }

    /// <summary>
    /// Gets or sets the relay instance that holds the row (column <c>claimed_by</c>, at most 200 characters); <see langword="null"/> when
    /// none does.
    /// </summary>
    public string? ClaimedBy { get; set; }

    /// <summary>Gets or sets until when the claim holds (column <c>claimed_until</c>); <see langword="null"/> when the row is not claimed.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>Gets or sets when the transport confirmed the message (column <c>published_at</c>); <see langword="null"/> before.</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>
    /// Gets or sets when the row was parked at the attempt limit (column <c>parked_at</c>); <see langword="null"/> when it is not parked.
    /// </summary>
    public DateTimeOffset? ParkedAt { get; set; }

    /// <summary>
    /// Gets or sets when an operator discarded the parked row (column <c>discarded_at</c>); <see langword="null"/> when it was not discarded.
    /// A discarded row is never published and no longer blocks its partition key.
    /// </summary>
    public DateTimeOffset? DiscardedAt { get; set; }
}
