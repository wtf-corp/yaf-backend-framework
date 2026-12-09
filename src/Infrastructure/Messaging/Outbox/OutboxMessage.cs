using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>One row of <c>yaf_outbox</c> (06 §3): the fully formed envelope of an integration message and the keys the claim and the
/// transport need. The publisher hands it to <see cref="IOutboxStore.Add"/>; <see cref="IOutboxStore.ClaimAsync"/> returns it.</summary>
public sealed class OutboxMessage
{
    /// <summary>Creates a row.</summary>
    /// <param name="id">The message id, the envelope's <c>id</c> and the row's key; ids of one unit of work increase.</param>
    /// <param name="tenantId">The tenant whose operation published the message, the envelope's <c>yaftenant</c>.</param>
    /// <param name="type">The wire name of the integration event, the envelope's <c>type</c>.</param>
    /// <param name="envelope">The CloudEvents envelope as JSON (06 §5), its <c>data</c> protected when the event has classified members.</param>
    /// <param name="createdAt">When the message was published.</param>
    /// <exception cref="ArgumentException"><paramref name="type"/> or <paramref name="envelope"/> is <see langword="null"/> or empty.</exception>
    public OutboxMessage(MessageId id, TenantId tenantId, string type, string envelope, DateTimeOffset createdAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentException.ThrowIfNullOrEmpty(envelope);
        Id = id;
        TenantId = tenantId;
        Type = type;
        Envelope = envelope;
        CreatedAt = createdAt;
        NotBefore = createdAt;
    }

    /// <summary>Gets the message id, the envelope's <c>id</c>.</summary>
    public MessageId Id { get; }

    /// <summary>Gets the tenant whose operation published the message.</summary>
    public TenantId TenantId { get; }

    /// <summary>Gets the wire name of the integration event.</summary>
    public string Type { get; }

    /// <summary>Gets the CloudEvents envelope as JSON.</summary>
    public string Envelope { get; }

    /// <summary>Gets when the message was published.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the key whose messages are published in order; <see langword="null"/> when the order does not matter.</summary>
    public string? PartitionKey { get; init; }

    /// <summary>Gets the id by which a broker with deduplication drops a repeat; <see langword="null"/> for none.</summary>
    public string? DeduplicationId { get; init; }

    /// <summary>Gets the time before which the row is not claimed; <see cref="CreatedAt"/> unless the publisher asked for a delay.</summary>
    public DateTimeOffset NotBefore { get; init; }

    /// <summary>Gets how often publishing the row has failed; 0 for a new row.</summary>
    public int Attempts { get; init; }
}
