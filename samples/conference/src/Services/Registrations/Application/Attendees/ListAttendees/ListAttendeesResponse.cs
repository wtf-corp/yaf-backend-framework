namespace YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;

/// <summary>The outcome of <see cref="ListAttendeesQuery"/>: one page of the attendees.</summary>
/// <param name="Items">The attendees of the page, ordered by family name and then by id.</param>
/// <param name="HasMore">Whether attendees follow this page.</param>
public sealed record ListAttendeesResponse(IReadOnlyList<AttendeeResponse> Items, bool HasMore);
