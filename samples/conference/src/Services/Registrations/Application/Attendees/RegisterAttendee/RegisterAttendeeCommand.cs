using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

/// <summary>Registers an attendee. Its members are the input, and the body of the HTTP request (04 §2).</summary>
/// <param name="Email">The email address the organiser reaches the attendee at.</param>
/// <param name="GivenName">The attendee's given name; at most 100 characters.</param>
/// <param name="FamilyName">The attendee's family name, by which the list of attendees is sorted; at most 100 characters.</param>
/// <param name="DietaryNote">What the attendee says about their diet, at most 500 characters; or <see langword="null"/>.</param>
[RequiresPermission("attendees", "manage")]
public sealed record RegisterAttendeeCommand(
    [property: PersonalData(PersonalDataCategory.Contact)] string Email,
    [property: PersonalData(PersonalDataCategory.Identity)] string GivenName,
    [property: PersonalData(PersonalDataCategory.Identity)] string FamilyName,
    [property: SensitivePersonalData(PersonalDataCategory.Health)] string? DietaryNote) : ICommand<Result<RegisterAttendeeResponse>>;
