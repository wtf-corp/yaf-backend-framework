using System.Collections.ObjectModel;

namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// A message that a transport delivers to a <see cref="MessageHandler"/> (06 §6): the members of an <see cref="OutgoingMessage"/>, and what
/// the broker knows about this delivery.
/// </summary>
public sealed class IncomingMessage
{
    /// <summary>Creates a delivered message.</summary>
    /// <param name="id">The message id, the envelope's <c>id</c>.</param>
    /// <param name="type">The wire name of the integration event, the envelope's <c>type</c>.</param>
    /// <param name="body">The serialized envelope, as the broker delivered it: one that cannot be read is the consumer's to dead-letter.</param>
    /// <param name="deliveryCount">How often the message has been delivered, this delivery included.</param>
    /// <param name="enqueuedAt">When the broker accepted the message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> or <paramref name="type"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="deliveryCount"/> is less than 1.</exception>
    public IncomingMessage(string id, string type, ReadOnlyMemory<byte> body, int deliveryCount, DateTimeOffset enqueuedAt)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfLessThan(deliveryCount, 1);
        Id = id;
        Type = type;
        Body = body;
        DeliveryCount = deliveryCount;
        EnqueuedAt = enqueuedAt;
    }

    /// <summary>Gets the message id, the envelope's <c>id</c>.</summary>
    public string Id { get; }

    /// <summary>Gets the wire name of the integration event, the envelope's <c>type</c>.</summary>
    public string Type { get; }

    /// <summary>Gets the serialized envelope.</summary>
    public ReadOnlyMemory<byte> Body { get; }

    /// <summary>Gets the media type of <see cref="Body"/>; by default a CloudEvents envelope in structured JSON mode (06 §5).</summary>
    public string ContentType { get; init; } = "application/cloudevents+json";

    /// <summary>Gets the headers the broker carried beside the body; empty by default.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>Gets the key whose messages are delivered in order; <see langword="null"/> when the publisher gave none.</summary>
    public string? PartitionKey { get; init; }

    /// <summary>Gets the deduplication id the publisher gave; <see langword="null"/> for none.</summary>
    public string? DeduplicationId { get; init; }

    /// <summary>Gets the time before which the message was not to be delivered; <see langword="null"/> when the publisher gave none.</summary>
    public DateTimeOffset? NotBefore { get; init; }

    /// <summary>Gets how often the message has been delivered, this delivery included.</summary>
    public int DeliveryCount { get; }

    /// <summary>Gets when the broker accepted the message.</summary>
    public DateTimeOffset EnqueuedAt { get; }

    /// <summary>Gets the broker's own object for this delivery, for the transport that delivered it; <see langword="null"/> when it has none.</summary>
    public object? NativeHandle { get; init; }
}
