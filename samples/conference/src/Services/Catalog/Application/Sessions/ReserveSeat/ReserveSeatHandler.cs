using YAF.Application;
using YAF.Application.Messaging;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ReserveSeat;

/// <summary>
/// Reserves the seat and answers through the outbox, keyed by the session, so that the events of one session keep their order: a reserved
/// seat with <see cref="SeatReservedV1"/>, a refusal with <see cref="SeatReservationRejectedV1"/> and its error code. A refusal is an answer,
/// not a failure, so the command succeeds and the unit of work commits the answer with the inbox row. The answers carry the typed ids'
/// values, since a contract holds no domain type (06 §2).
/// </summary>
internal sealed class ReserveSeatHandler(ISessionRepository sessions, IIntegrationEventPublisher publisher)
    : IRequestHandler<ReserveSeatCommand, Result>
{
    public async ValueTask<Result> HandleAsync(ReserveSeatCommand request, CancellationToken ct)
    {
        var options = new PublishOptions(PartitionKey: request.SessionId.ToString());
        var session = await sessions.FindAsync(request.SessionId, ct).ConfigureAwait(false);
        var reserved = session?.ReserveSeat(request.RegistrationId) ?? Session.Errors.NotFound;
        if (reserved.IsFailure)
        {
            publisher.Publish(
                new SeatReservationRejectedV1(request.SessionId.Value, request.RegistrationId.Value, reserved.FirstError.Code), options);
            return Result.Success();
        }

        await sessions.UpdateAsync(session!, ct).ConfigureAwait(false);
        publisher.Publish(new SeatReservedV1(request.SessionId.Value, request.RegistrationId.Value), options);
        return Result.Success();
    }
}
