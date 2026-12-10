using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

/// <summary>The outcome of <see cref="RegisterAttendeeCommand"/>.</summary>
/// <param name="Id">The id of the new attendee.</param>
public sealed record RegisterAttendeeResponse(AttendeeId Id);
