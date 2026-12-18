using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.ReleaseSeat;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Contracts.Registrations;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.IntegrationEvents;

/// <summary>
/// Releases a seat when Registrations asks, after a registration was cancelled (16 §1.1, §3: the compensation). It runs as the service's
/// system principal in the tenant of the message, so it may send the system-only <see cref="ReleaseSeatCommand"/>. The change and the inbox
/// row commit together, so a message delivered again changes nothing (06 §4). The contract carries plain guids; they become Catalog's own
/// <see cref="SessionId"/> and <see cref="RegistrationId"/> here, before anything is sent.
/// </summary>
[Consumer("catalog.seat-release")]
internal sealed class ReleaseSeatOnRequest(IDispatcher dispatcher) : IIntegrationEventHandler<ReleaseSeatRequestedV1>
{
    public async ValueTask<Result> HandleAsync(ReleaseSeatRequestedV1 e, MessageContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new ReleaseSeatCommand(SessionId.From(e.SessionId), RegistrationId.From(e.RegistrationId)), ct)
            .ConfigureAwait(false);
}
