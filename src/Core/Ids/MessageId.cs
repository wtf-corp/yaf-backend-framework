namespace YAF.Core.Ids;

/// <summary>Identifies one integration message: the id of its outbox row and of its envelope, which the inbox records per consumer.</summary>
[TypedId]
public readonly partial record struct MessageId;
