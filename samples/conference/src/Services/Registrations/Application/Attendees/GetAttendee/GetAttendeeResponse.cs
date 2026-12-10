using YAF.Core.Classification;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;

/// <summary>The outcome of <see cref="GetAttendeeQuery"/>: the attendee with their personal data in clear.</summary>
/// <param name="Id">The attendee's id.</param>
/// <param name="Email">The email address in clear; <see langword="null"/> once the attendee's key is destroyed.</param>
/// <param name="GivenName">The given name in clear; <see langword="null"/> once the attendee's key is destroyed.</param>
/// <param name="FamilyName">The family name, which the store keeps in clear.</param>
/// <param name="DietaryNote">
/// What the attendee says about their diet, in clear; <see langword="null"/> when they said nothing, or once their key is destroyed.
/// </param>
public sealed record GetAttendeeResponse(
    AttendeeId Id,
    [property: PersonalData(PersonalDataCategory.Contact)] string? Email,
    [property: PersonalData(PersonalDataCategory.Identity)] string? GivenName,
    [property: PersonalData(PersonalDataCategory.Identity)] string FamilyName,
    [property: SensitivePersonalData(PersonalDataCategory.Health)] string? DietaryNote);
