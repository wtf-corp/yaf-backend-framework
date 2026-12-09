using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Consuming;

/// <summary>A message the consumer runtime dead-letters on a transport without <c>DeadLetter</c>, for <see cref="IDeadLetterStore.AddAsync"/>
/// (06 §6): the envelope as delivered and why. Of an envelope that cannot be read, the id, the type and the tenant are unknown.</summary>
public sealed class DeadLetteredMessage
{
    /// <summary>Creates a dead letter.</summary>
    /// <param name="consumer">The consumer whose handler gave it up, or the service's subscription when no handler was reached.</param>
    /// <param name="reason">Why it was dead-lettered, such as <c>Input.InvalidCharacters</c>; never a value of the payload.</param>
    /// <param name="envelope">The envelope as the transport delivered it.</param>
    /// <param name="deliveryCount">How often the message was delivered.</param>
    /// <param name="deadAt">When it was dead-lettered.</param>
    /// <exception cref="ArgumentException"><paramref name="consumer"/> or <paramref name="reason"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="deliveryCount"/> is less than 1.</exception>
    public DeadLetteredMessage(string consumer, string reason, ReadOnlyMemory<byte> envelope, int deliveryCount, DateTimeOffset deadAt)
    {
        ArgumentException.ThrowIfNullOrEmpty(consumer);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        ArgumentOutOfRangeException.ThrowIfLessThan(deliveryCount, 1);
        Consumer = consumer;
        Reason = reason;
        Envelope = envelope;
        DeliveryCount = deliveryCount;
        DeadAt = deadAt;
    }

    /// <summary>Gets the consumer, or the subscription when no handler was reached.</summary>
    public string Consumer { get; }

    /// <summary>Gets why the message was dead-lettered.</summary>
    public string Reason { get; }

    /// <summary>Gets the envelope as the transport delivered it.</summary>
    public ReadOnlyMemory<byte> Envelope { get; }

    /// <summary>Gets how often the message was delivered.</summary>
    public int DeliveryCount { get; }

    /// <summary>Gets when the message was dead-lettered.</summary>
    public DateTimeOffset DeadAt { get; }

    /// <summary>Gets the message id; <see langword="null"/> when the envelope cannot be read.</summary>
    public MessageId? MessageId { get; init; }

    /// <summary>Gets the wire name of the event; <see langword="null"/> when the envelope cannot be read.</summary>
    public string? Type { get; init; }

    /// <summary>Gets the envelope's tenant; <see langword="null"/> when it has no readable one, and the store writes the empty tenant id.</summary>
    public TenantId? TenantId { get; init; }
}
