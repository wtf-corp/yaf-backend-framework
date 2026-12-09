using YAF.Core.Ids;

namespace YAF.Application.Messaging;

/// <summary>What the consumer runtime knows of the message an <see cref="IIntegrationEventHandler{TEvent}"/> handles.</summary>
/// <param name="MessageId">The message's id, the id of its outbox row and of its envelope, which the inbox records per consumer; the same at every delivery.</param>
/// <param name="Type">The event's name on the wire, such as <c>conference.catalog.session-published.v1</c>.</param>
/// <param name="Consumer">The handler's consumer name (<see cref="ConsumerAttribute"/>, by default the handler's type name).</param>
/// <param name="DeliveryCount">How many times the message was delivered, this delivery included; 1 at the first.</param>
/// <param name="EnqueuedAt">When the message was handed to the transport.</param>
/// <param name="PartitionKey">The partition key the publisher gave, if any.</param>
public sealed record MessageContext(MessageId MessageId, string Type, string Consumer, int DeliveryCount, DateTimeOffset EnqueuedAt, string? PartitionKey);
