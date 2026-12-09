namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// The answer of a <see cref="MessageHandler"/> to one delivered message: its <see cref="Kind"/>, and for a dead letter the reason. Obtain one
/// from <see cref="Ack"/>, <see cref="Retry"/> or <see cref="DeadLetter"/>; the default value is <see cref="Ack"/>.
/// </summary>
public readonly record struct Settlement
{
    private Settlement(SettlementKind kind, string? reason) => (Kind, Reason) = (kind, reason);

    /// <summary>Gets a settlement that removes the message: it was handled.</summary>
    public static Settlement Ack => default;

    /// <summary>Gets a settlement that asks for the message again, until the transport's delivery limit.</summary>
    public static Settlement Retry => new(SettlementKind.Retry, null);

    /// <summary>Gets what the transport does with the message.</summary>
    public SettlementKind Kind { get; }

    /// <summary>Gets why the message was dead-lettered; <see langword="null"/> for any other kind.</summary>
    public string? Reason { get; }

    /// <summary>Creates a settlement that moves the message to the dead letters at once.</summary>
    /// <param name="reason">Why the message cannot be handled, such as an error code. Never a value of the message.</param>
    /// <returns>The settlement.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is <see langword="null"/>, empty or white space.</exception>
    public static Settlement DeadLetter(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new Settlement(SettlementKind.DeadLetter, reason);
    }
}
