using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Core.Results;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Samples.Conference.Registrations.Application.Registrations.Settle;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Registrations.Events;

namespace YAF.Samples.Conference.Registrations.Application.Registrations;

#region process-manager
/// <summary>
/// Takes a submitted registration through its seat (16 §1.1; 04 §9). It asks Catalog for a seat and waits 10 minutes for the answer: a
/// reserved seat confirms the registration, a refused one rejects it with Catalog's reason, and no answer cancels it and asks Catalog to release
/// the seat, in case one was reserved after all. It routes and decides nothing: the aggregate decides, through the <c>[SystemOnly]</c> commands
/// it sends. Both requests carry the session's id as partition key, so that Catalog receives the release after the reservation (06 §3.1).
/// </summary>
/// <remarks>
/// The consumer name is fixed, so that moving or renaming the class does not change its inbox key or the type of its rows. The contracts carry
/// plain ids: the process turns them into Registrations' typed ids at its edge, and publishes their values.
/// </remarks>
[Consumer("registrations.registration-process")]
internal sealed class RegistrationProcess : ProcessManager<RegistrationProcess.State>,
    IStartedBy<RegistrationSubmitted>, IHandles<SeatReservedV1>, IHandles<SeatReservationRejectedV1>, IHandlesTimeout<ReservationTimedOut>
{
    private static readonly TimeSpan s_reservationTime = TimeSpan.FromMinutes(10);

    public ValueTask<Result> HandleAsync(RegistrationSubmitted message, IProcessContext context, CancellationToken ct)
    {
        Data.RegistrationId = message.RegistrationId;
        Data.SessionId = message.SessionId;
        context.Publish(new ReserveSeatRequestedV1(message.SessionId.Value, message.RegistrationId.Value), BySession());
        context.RequestTimeout(new ReservationTimedOut(), s_reservationTime);
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(SeatReservedV1 message, IProcessContext context, CancellationToken ct)
    {
        context.Send(new ConfirmRegistrationCommand(RegistrationId.From(message.RegistrationId)));
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }

    public ValueTask<Result> HandleAsync(SeatReservationRejectedV1 message, IProcessContext context, CancellationToken ct)
    {
        context.Send(new RejectRegistrationCommand(RegistrationId.From(message.RegistrationId), message.Reason));
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }

    // The compensation: nothing rolls back by itself.
    public ValueTask<Result> HandleAsync(ReservationTimedOut timeout, IProcessContext context, CancellationToken ct)
    {
        context.Send(new CancelRegistrationCommand(Data.RegistrationId, "registrations.registration.timed_out"));
        context.Publish(new ReleaseSeatRequestedV1(Data.SessionId.Value, Data.RegistrationId.Value), BySession());
        context.Complete();
        return ValueTask.FromResult(Result.Success());
    }

    protected override void Correlate(ICorrelationBuilder c) => c
        .On<RegistrationSubmitted>(e => e.RegistrationId)
        .On<SeatReservedV1>(e => e.RegistrationId)
        .On<SeatReservationRejectedV1>(e => e.RegistrationId);

    private PublishOptions BySession() => new(PartitionKey: Data.SessionId.ToString());

    /// <summary>The state of one registration's process: its id and its session's, and nothing classified.</summary>
    internal sealed class State : ProcessState
    {
        /// <summary>Gets or sets the registration's id.</summary>
        public RegistrationId RegistrationId { get; set; }

        /// <summary>Gets or sets the id of the session the registration is for.</summary>
        public SessionId SessionId { get; set; }
    }
}
#endregion
