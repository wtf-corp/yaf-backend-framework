namespace YAF.Core.Messaging;

/// <summary>
/// What the outbox relay does with later events of the same partition key while an event of this type is parked, that is, has
/// failed its maximum number of publish attempts.
/// </summary>
public enum OnParked
{
    /// <summary>The parked event keeps blocking later events of its partition key until an operator releases or discards it, so their order is kept. The default.</summary>
    Block = 0,

    /// <summary>Later events of the partition key are published past the parked one. For event types whose order does not matter.</summary>
    SkipAndContinue = 1,
}
