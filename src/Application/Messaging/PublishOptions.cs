namespace YAF.Application.Messaging;

/// <summary>How an integration event is published (<see cref="IIntegrationEventPublisher.Publish{T}"/>). Every value is optional.</summary>
/// <param name="PartitionKey">
/// The key that orders events: events of one key are sent, and on a transport that keeps order handled, in the order they were published.
/// </param>
/// <param name="NotBefore">The earliest time the event is sent.</param>
/// <param name="DeduplicationId">The id by which a transport that removes duplicates recognises the same event published twice.</param>
public sealed record PublishOptions(string? PartitionKey = null, DateTimeOffset? NotBefore = null, string? DeduplicationId = null);
