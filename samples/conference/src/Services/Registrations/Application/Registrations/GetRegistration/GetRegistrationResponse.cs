using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;

/// <summary>
/// The outcome of <see cref="GetRegistrationQuery"/>: ids, a status and a code, and no personal data. On the wire each id is a bare guid
/// string and the status its name.
/// </summary>
/// <param name="Id">The registration's id.</param>
/// <param name="AttendeeId">The id of the attendee the registration is for.</param>
/// <param name="SessionId">The id of the session the registration is for.</param>
/// <param name="Status">Where the registration is in its lifecycle.</param>
/// <param name="Reason">The code of why it was rejected or cancelled, or <see langword="null"/> while it is neither.</param>
public sealed record GetRegistrationResponse(
    RegistrationId Id, AttendeeId AttendeeId, SessionId SessionId, RegistrationStatus Status, string? Reason);
