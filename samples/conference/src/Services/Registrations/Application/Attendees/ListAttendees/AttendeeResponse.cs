using YAF.Core.Classification;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;

/// <summary>
/// An attendee as <see cref="ListAttendeesQuery"/> lists them: without the dietary note, which only <c>GetAttendee</c> returns.
/// </summary>
/// <param name="Id">The attendee's id.</param>
/// <param name="Email">The email address in clear; <see langword="null"/> once the attendee's key is destroyed.</param>
/// <param name="GivenName">The given name in clear; <see langword="null"/> once the attendee's key is destroyed.</param>
/// <param name="FamilyName">The family name, which the store keeps in clear.</param>
public sealed record AttendeeResponse(
    AttendeeId Id,
    [property: PersonalData(PersonalDataCategory.Contact)] string? Email,
    [property: PersonalData(PersonalDataCategory.Identity)] string? GivenName,
    [property: PersonalData(PersonalDataCategory.Identity)] string FamilyName);
