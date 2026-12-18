using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.IntegrationEvents;

/// <summary>
/// Cancels the registrations of a session Catalog cancelled (16 §1.1): it schedules <see cref="CancelRegistrationsForSession"/>, which fans out
/// one job per open registration. It takes the second version of the event only. It runs as the service's system principal in the tenant of
/// the message, with whoever cancelled the session as initiator; the job is stored with the inbox row in one transaction, and carries the
/// session as its deduplication key. The contract carries the session's id as a guid; it becomes Registrations' own <see cref="SessionId"/>
/// here, before anything is scheduled.
/// </summary>
#region consumer
[Consumer("registrations.session-cancellation")]
internal sealed class CancelRegistrationsOnSessionCancelled(IJobScheduler scheduler) : IIntegrationEventHandler<SessionCancelledV2>
{
    public ValueTask<Result> HandleAsync(SessionCancelledV2 e, MessageContext context, CancellationToken ct)
    {
        var session = SessionId.From(e.SessionId);
        scheduler.Schedule(
            new CancelRegistrationsForSession(session.Value),
            new JobOptions(DeduplicationKey: $"registrations.cancel-registrations-for-session:{session}"));
        return ValueTask.FromResult(Result.Success());
    }
}
#endregion
