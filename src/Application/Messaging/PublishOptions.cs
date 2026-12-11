namespace YAF.Application.Messaging;

/// <summary>How an integration event is published (<see cref="IIntegrationEventPublisher.Publish{T}"/>). Every value is optional.</summary>
/// <param name="PartitionKey">
/// The key that orders events per tenant and key: events of one tenant and key are sent, and on a transport that keeps order handled, in the
/// order they were published; another tenant's events of the same key are not held back by them.
/// </param>
/// <param name="NotBefore">The earliest time the event is sent.</param>
/// <param name="DeduplicationId">
/// The id by which a transport that removes duplicates recognises the same event published twice. It has no effect through the outbox:
/// the outbox does not store it, so an event published that way reaches the transport without it, and the inbox is its only deduplication.
/// </param>
public sealed record PublishOptions(string? PartitionKey = null, DateTimeOffset? NotBefore = null, string? DeduplicationId = null);
