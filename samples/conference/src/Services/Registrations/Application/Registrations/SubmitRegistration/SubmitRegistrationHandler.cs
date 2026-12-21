using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;

/// <summary>
/// Submits a pending registration for an attendee and a session the caller can see, and adds it to the repository; the unit of work stores
/// it. An attendee or a session of another tenant is unknown, as one that does not exist. Only whether the attendee exists is asked, so none of
/// its personal data is decrypted.
/// </summary>
internal sealed class SubmitRegistrationHandler(
    IAttendeeReadModel attendees, ISessionSummaryReadModel sessions, IRegistrationRepository registrations)
    : IRequestHandler<SubmitRegistrationCommand, Result<SubmitRegistrationResponse>>
{
    public async ValueTask<Result<SubmitRegistrationResponse>> HandleAsync(SubmitRegistrationCommand request, CancellationToken ct)
    {
        List<Error> refusals = [];
        if (!await attendees.ExistsAsync(request.AttendeeId, ct).ConfigureAwait(false))
        {
            refusals.Add(Errors.UnknownAttendee.At("attendeeId"));
        }

        if (await sessions.GetAsync(request.SessionId, ct).ConfigureAwait(false) is null)
        {
            refusals.Add(Errors.UnknownSession.At("sessionId"));
        }

        if (refusals.Count > 0)
        {
            return refusals.ToArray();
        }

        var registration = Registration.Submit(RegistrationId.New(), request.AttendeeId, request.SessionId);
        if (registration.IsFailure)
        {
            return registration.Errors.ToArray();
        }

        await registrations.AddAsync(registration.Value, ct).ConfigureAwait(false);
        return new SubmitRegistrationResponse(registration.Value.Id);
    }

    /// <summary>
    /// The refusals of <see cref="SubmitRegistrationCommand"/>. Their codes are pinned under <c>registrations.registration.</c>, the
    /// registration's own prefix, since they refuse a registration.
    /// </summary>
    internal sealed class Errors : IErrorCatalog
    {
        /// <summary>No attendee with the id is visible to the caller: code <c>registrations.registration.unknown_attendee</c>.</summary>
        [ErrorCode("registrations.registration.unknown_attendee")]
        public static readonly ErrorDescriptor UnknownAttendee = Error.Validation("No attendee with this id is known.");

        /// <summary>
        /// Registrations keeps no summary of a session with the id that is visible to the caller, so it was never published: code
        /// <c>registrations.registration.unknown_session</c>.
        /// </summary>
        [ErrorCode("registrations.registration.unknown_session")]
        public static readonly ErrorDescriptor UnknownSession = Error.Validation("No published session with this id is known.");

        private Errors()
        {
        }
    }
}
