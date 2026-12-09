namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>What a transport does with a message once its handler has returned (06 §6).</summary>
public enum SettlementKind
{
    /// <summary>The message was handled; the transport removes it.</summary>
    Ack,

    /// <summary>The message was not handled; the transport delivers it again until its delivery limit.</summary>
    Retry,

    /// <summary>The message cannot be handled; the transport moves it to its dead letters at once.</summary>
    DeadLetter,
}
