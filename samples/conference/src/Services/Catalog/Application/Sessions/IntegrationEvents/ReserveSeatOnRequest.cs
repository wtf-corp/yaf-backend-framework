using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Application.Sessions.ReserveSeat;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Contracts.Registrations;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.IntegrationEvents;

/// <summary>
/// Reserves a seat when Registrations asks for one (16 §1.1). It runs as the service's system principal in the tenant of the message, with
/// the registrant as initiator, so it may send the system-only <see cref="ReserveSeatCommand"/>. The seat, the answer and the inbox row
/// commit together, so a message delivered again changes and publishes nothing (06 §4). The contract carries plain guids; they become
/// Catalog's own <see cref="SessionId"/> and <see cref="RegistrationId"/> here, before anything is sent.
/// </summary>
[Consumer("catalog.seat-reservation")]
internal sealed class ReserveSeatOnRequest(IDispatcher dispatcher) : IIntegrationEventHandler<ReserveSeatRequestedV1>
{
    public async ValueTask<Result> HandleAsync(ReserveSeatRequestedV1 e, MessageContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new ReserveSeatCommand(SessionId.From(e.SessionId), RegistrationId.From(e.RegistrationId)), ct)
            .ConfigureAwait(false);
}
