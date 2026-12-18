using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.EventHandlers;

/// <summary>
/// Tells the other contexts that a session was cancelled (16 §1.1, §3): it publishes <see cref="SessionCancelledV2"/> and, beside it,
/// <see cref="SessionCancelledV1"/> for the consumers that have not moved to the second version yet, both through the outbox and keyed by the
/// session, so that the events of one session keep their order. It runs in the command's transaction, so a rolled-back cancel publishes
/// nothing (06 §3).
/// </summary>
internal sealed class PublishSessionCancelled(IIntegrationEventPublisher publisher) : IDomainEventHandler<SessionCancelled>
{
    public ValueTask<Result> HandleAsync(SessionCancelled domainEvent, CancellationToken ct)
    {
        // A contract holds no domain type (06 §2): both versions carry the session's id as a guid, the typed id's value.
        var options = new PublishOptions(PartitionKey: domainEvent.SessionId.ToString());
        publisher.Publish(new SessionCancelledV1(domainEvent.SessionId.Value), options);
        publisher.Publish(new SessionCancelledV2(domainEvent.SessionId.Value, domainEvent.OccurredAt), options);
        return ValueTask.FromResult(Result.Success());
    }
}
