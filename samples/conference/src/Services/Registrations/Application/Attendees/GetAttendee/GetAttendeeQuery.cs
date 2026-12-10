using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;

/// <summary>
/// Reads one attendee, with their personal data in clear. An attendee the caller cannot see, another tenant's among them, is not found.
/// </summary>
/// <param name="Id">The attendee's id.</param>
// [AuditRead] comes with M12, which adds read audit (18 §2; plan 0027, Q4).
[RequiresPermission("attendees", "view")]
public sealed record GetAttendeeQuery(AttendeeId Id) : IQuery<Result<GetAttendeeResponse>>;
