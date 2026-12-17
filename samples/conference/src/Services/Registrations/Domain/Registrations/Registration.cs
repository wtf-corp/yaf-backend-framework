using YAF.Core;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Domain.StateMachines;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations.Events;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

/// <summary>
/// An attendee's registration for a session. It starts <see cref="RegistrationStatus.Pending"/> and moves through <see cref="Lifecycle"/>.
/// </summary>
public sealed partial class Registration : AggregateRoot<RegistrationId, Registration, Registration.IMemento>, IOriginator<Registration, Registration.IMemento>
{
    /// <summary>
    /// The allowed transitions: a pending registration is confirmed, rejected or cancelled, a confirmed one can still be cancelled, and a rejected
    /// or cancelled one is final. Any other trigger fails with <see cref="Errors.TransitionNotAllowed"/>.
    /// </summary>
    public static readonly StateMachine<RegistrationStatus, RegistrationTrigger> Lifecycle =
        StateMachine<RegistrationStatus, RegistrationTrigger>.Define(b => b
            .From(RegistrationStatus.Pending).On(RegistrationTrigger.Confirm).To(RegistrationStatus.Confirmed)
            .From(RegistrationStatus.Pending).On(RegistrationTrigger.Reject).To(RegistrationStatus.Rejected)
            .From(RegistrationStatus.Pending).On(RegistrationTrigger.Cancel).To(RegistrationStatus.Cancelled)
            .From(RegistrationStatus.Confirmed).On(RegistrationTrigger.Cancel).To(RegistrationStatus.Cancelled)
            .Otherwise(Errors.TransitionNotAllowed));

    private Registration(RegistrationId id)
        : base(id)
    {
    }

    /// <summary>Gets the id of the attendee the registration is for.</summary>
    public AttendeeId AttendeeId { get; private set; }

    /// <summary>Gets the id of the session the registration is for.</summary>
    public SessionId SessionId { get; private set; }

    /// <summary>Gets where the registration is in its lifecycle.</summary>
    public RegistrationStatus Status { get; private set; } = RegistrationStatus.Pending;

    /// <summary>Gets the code of why the registration was rejected or cancelled, or <see langword="null"/> while it is neither.</summary>
    public string? Reason { get; private set; }

    /// <summary>Submits a pending registration and raises <see cref="RegistrationSubmitted"/>.</summary>
    /// <param name="id">The new registration's id, from <see cref="RegistrationId.New"/>.</param>
    /// <param name="attendeeId">The id of the attendee it is for.</param>
    /// <param name="sessionId">The id of the session it is for.</param>
    /// <returns>The registration.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/>, <paramref name="attendeeId"/> or <paramref name="sessionId"/> is the default of its type.</exception>
    public static Result<Registration> Submit(RegistrationId id, AttendeeId attendeeId, SessionId sessionId)
    {
        Guard.NotDefault(attendeeId);
        Guard.NotDefault(sessionId);

        var registration = new Registration(id) { AttendeeId = attendeeId, SessionId = sessionId };
        registration.Raise(new RegistrationSubmitted(id, attendeeId, sessionId));
        return registration;
    }

    /// <summary>Restores a registration from its stored state, without checking it.</summary>
    /// <param name="memento">The stored state.</param>
    /// <returns>The registration.</returns>
    public static Registration Restore(IMemento memento)
    {
        Guard.NotNull(memento);
        var registration = new Registration(RegistrationId.From(memento.Id));
        registration.RestoreFrom(memento);
        return registration;
    }

    /// <summary>Confirms a pending registration: its seat is reserved.</summary>
    /// <returns>Success, or the error <see cref="Errors.TransitionNotAllowed"/> when the registration is not pending.</returns>
    public Result Confirm() => Move(RegistrationTrigger.Confirm, reason: null);

    /// <summary>Rejects a pending registration: no seat could be reserved.</summary>
    /// <param name="reason">The code of why, for example the error code of the refused reservation.</param>
    /// <returns>Success, or the error <see cref="Errors.TransitionNotAllowed"/> when the registration is not pending.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or blank.</exception>
    public Result Reject(string reason)
    {
        Guard.NotNullOrWhiteSpace(reason);
        return Move(RegistrationTrigger.Reject, reason);
    }

    /// <summary>Cancels a pending or confirmed registration.</summary>
    /// <param name="reason">The code of why, for example that the seat was not reserved in time or that the session was cancelled.</param>
    /// <returns>Success, or the error <see cref="Errors.TransitionNotAllowed"/> when the registration is rejected or cancelled.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or blank.</exception>
    public Result Cancel(string reason)
    {
        Guard.NotNullOrWhiteSpace(reason);
        return Move(RegistrationTrigger.Cancel, reason);
    }

    // Fires the trigger from the current status and changes nothing when the lifecycle refuses it.
    private Result Move(RegistrationTrigger trigger, string? reason)
    {
        var next = Lifecycle.Fire(Status, trigger);
        if (next.IsFailure)
        {
            return Result.Failure(next.Errors);
        }

        Status = next.Value;
        Reason = reason;
        return Result.Success();
    }
}
