using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;

/// <summary>
/// Submits a registration of an attendee for a session. Its members are the input, and the body of the HTTP request (04 §2), where each id
/// is a bare guid string. The attendee is one <c>RegisterAttendee</c> registered, and the session one whose summary Registrations keeps.
/// </summary>
/// <param name="AttendeeId">The id of the attendee to register.</param>
/// <param name="SessionId">The id of the session to register for.</param>
[RequiresPermission("registrations", "submit")]
public sealed record SubmitRegistrationCommand(AttendeeId AttendeeId, SessionId SessionId) : ICommand<Result<SubmitRegistrationResponse>>;
