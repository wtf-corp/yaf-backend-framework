using YAF.Core.Classification;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;

/// <summary>A speaker of a session, as <see cref="ListSpeakersQuery"/> lists it.</summary>
/// <param name="Id">The speaker's id.</param>
/// <param name="Email">The email address in clear; <see langword="null"/> once the speaker's key is destroyed.</param>
/// <param name="GivenName">The given name in clear; <see langword="null"/> once the speaker's key is destroyed.</param>
/// <param name="FamilyName">The family name, which the store keeps in clear.</param>
public sealed record SpeakerResponse(
    SpeakerId Id,
    [property: PersonalData(PersonalDataCategory.Contact)] string? Email,
    [property: PersonalData(PersonalDataCategory.Identity)] string? GivenName,
    [property: PersonalData(PersonalDataCategory.Identity)] string FamilyName);
