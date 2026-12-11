using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.IntegrationEvents;

/// <summary>
/// Keeps Registrations' summary of each session Catalog publishes (16 §1.1). It runs as the service's system principal in the tenant of the
/// message, whoever published the session, so it may send the system-only <see cref="RefreshSessionSummaryCommand"/>. The summary is stored
/// with the inbox row in one transaction, so a message delivered again changes nothing (06 §4).
/// </summary>
[Consumer("registrations.session-summary")]
internal sealed class KeepSessionSummary(IDispatcher dispatcher) : IIntegrationEventHandler<SessionPublishedV1>
{
    public async ValueTask<Result> HandleAsync(SessionPublishedV1 e, MessageContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new RefreshSessionSummaryCommand(new SessionSummary(e.SessionId, e.Title, e.StartsAt, e.Capacity)), ct)
            .ConfigureAwait(false);
}
