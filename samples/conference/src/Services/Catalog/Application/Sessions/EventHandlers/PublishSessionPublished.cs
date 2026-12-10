using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Samples.Conference.Contracts.Catalog;
using ContractSessionId = YAF.Samples.Conference.Contracts.Catalog.SessionId;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.EventHandlers;

/// <summary>
/// Tells the other contexts that a session was published (16 §1.1): it reads the session the command has just changed through the
/// repository and publishes <see cref="SessionPublishedV1"/> through the outbox, keyed by the session, so that the events of one session
/// keep their order. It runs in the command's transaction, so a rolled-back publication publishes nothing (06 §3).
/// </summary>
#region domain-event-handler
internal sealed class PublishSessionPublished(IIntegrationEventPublisher publisher, ISessionRepository sessions)
    : IDomainEventHandler<SessionPublished>
{
    public async ValueTask<Result> HandleAsync(SessionPublished domainEvent, CancellationToken ct)
    {
        var session = await sessions.FindAsync(domainEvent.SessionId, ct).ConfigureAwait(false);
        if (session is null)
        {
            return Session.Errors.NotFound;
        }

        // The contract has its own session id, since a contract holds no domain type (06 §2); this is the one place they meet.
        publisher.Publish(
            new SessionPublishedV1(ContractSessionId.From(session.Id.Value), session.Title, session.Schedule?.Start, session.Capacity),
            new PublishOptions(PartitionKey: session.Id.ToString()));
        return Result.Success();
    }
}
#endregion
