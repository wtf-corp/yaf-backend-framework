namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// What a transport can do natively (06 §6). The runtime adapts to them: without <see cref="NativeDelay"/> the relay holds a delayed message,
/// ordering on a transport without <see cref="Ordering"/> fails at startup, and without <see cref="DeadLetter"/> the runtime parks the message.
/// </summary>
[Flags]
public enum TransportCapabilities
{
    /// <summary>None of the capabilities below.</summary>
    None = 0,

    /// <summary>Messages with the same partition key are delivered in the order they were published.</summary>
    Ordering = 1,

    /// <summary>The broker drops a message whose deduplication id it has already seen.</summary>
    Deduplication = 2,

    /// <summary>The broker holds a message until its not-before time, for short delays.</summary>
    NativeDelay = 4,

    /// <summary>The broker holds a message until its not-before time, however far away.</summary>
    LongDelay = 8,

    /// <summary>The transport publishes several messages in one call to the broker.</summary>
    Batching = 16,

    /// <summary>The broker keeps a message that was settled as a dead letter, or delivered too often.</summary>
    DeadLetter = 32,

    /// <summary>The broker groups messages into sessions by partition key.</summary>
    Sessions = 64,
}
