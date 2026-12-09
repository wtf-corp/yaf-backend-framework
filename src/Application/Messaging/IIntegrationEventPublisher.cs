using YAF.Core.Messaging;

namespace YAF.Application.Messaging;

/// <summary>
/// Publishes an integration event through the outbox (<c>06</c> §3): <see cref="Publish{T}"/> adds a row to <c>yaf_outbox</c> in the current
/// unit of work, and the outbox relay sends it to the broker after the commit. Nothing is sent when the unit of work rolls back.
/// </summary>
/// <remarks>
/// The row holds the whole envelope, built when it is written from the execution context: tenant, initiator, correlation id and the
/// trace context of the causing request. It is typically called from a domain event handler.
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed class PublishSessionPublished(IIntegrationEventPublisher publisher) : IDomainEventHandler&lt;SessionPublished&gt;
/// {
///     public ValueTask&lt;Result&gt; HandleAsync(SessionPublished domainEvent, CancellationToken ct)
///     {
///         publisher.Publish(new SessionPublishedV1(domainEvent.SessionId.Value, domainEvent.Title, domainEvent.StartsAt, domainEvent.Capacity));
///         return ValueTask.FromResult(Result.Success());
///     }
/// }
/// </code>
/// </example>
public interface IIntegrationEventPublisher
{
    /// <summary>Adds <paramref name="integrationEvent"/> to the outbox of the current unit of work.</summary>
    /// <typeparam name="T">The event type; it carries <see cref="IntegrationEventAttribute"/>.</typeparam>
    /// <param name="integrationEvent">The event to publish.</param>
    /// <param name="options">The partition key, the earliest time to send and the deduplication id, if any.</param>
    /// <exception cref="InvalidOperationException">No unit of work is open.</exception>
    void Publish<T>(T integrationEvent, PublishOptions? options = null)
        where T : IIntegrationEvent;
}
