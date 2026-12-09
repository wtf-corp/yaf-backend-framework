namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// Handles one message that a transport delivers to a subscription (06 §6). The transport settles the message as the returned
/// <see cref="Settlement"/> says.
/// </summary>
/// <param name="message">The delivered message.</param>
/// <param name="ct">Signals that the transport is stopping.</param>
/// <returns>What the transport does with the message.</returns>
public delegate ValueTask<Settlement> MessageHandler(IncomingMessage message, CancellationToken ct);
