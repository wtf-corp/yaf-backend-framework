using System.Collections.ObjectModel;

namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// A message that the relay hands to <see cref="IMessageTransport.PublishAsync"/> (06 §6): the envelope as bytes, with the attributes a
/// broker needs to route, order, deduplicate and delay it. A transport maps each member to its broker as 06 §6.1 says.
/// </summary>
public sealed class OutgoingMessage
{
    /// <summary>Creates a message.</summary>
    /// <param name="id">The message id, the envelope's <c>id</c>.</param>
    /// <param name="type">The wire name of the integration event, the envelope's <c>type</c>.</param>
    /// <param name="body">The serialized envelope.</param>
    /// <exception cref="ArgumentException"><paramref name="id"/> or <paramref name="type"/> is <see langword="null"/> or empty, or
    /// <paramref name="body"/> is empty.</exception>
    public OutgoingMessage(string id, string type, ReadOnlyMemory<byte> body)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(type);
        Id = id;
        Type = type;
        Body = body.IsEmpty ? throw new ArgumentException("The body of a message must not be empty.", nameof(body)) : body;
    }

    /// <summary>Gets the message id, the envelope's <c>id</c>.</summary>
    public string Id { get; }

    /// <summary>Gets the wire name of the integration event, the envelope's <c>type</c>.</summary>
    public string Type { get; }

    /// <summary>Gets the serialized envelope.</summary>
    public ReadOnlyMemory<byte> Body { get; }

    /// <summary>Gets the media type of <see cref="Body"/>; by default a CloudEvents envelope in structured JSON mode (06 §5).</summary>
    public string ContentType { get; init; } = "application/cloudevents+json";

    /// <summary>Gets the headers the broker carries beside the body; empty by default.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>
    /// Gets the key whose messages are delivered in order; <see langword="null"/> when the order does not matter. The relay orders per tenant and
    /// key: it gives <c>&lt;tenant id&gt;:&lt;key&gt;</c>, while the envelope's <c>yafpartition</c> keeps the publisher's key.
    /// </summary>
    public string? PartitionKey { get; init; }

    /// <summary>Gets the id by which a broker with <see cref="TransportCapabilities.Deduplication"/> drops a repeat; <see langword="null"/> for none.</summary>
    public string? DeduplicationId { get; init; }

    /// <summary>Gets the time before which the message must not be delivered; <see langword="null"/> for at once.</summary>
    public DateTimeOffset? NotBefore { get; init; }
}
