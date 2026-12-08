using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;

/// <summary>
/// Adds a speaker to a session. The speaker's members are the body of the HTTP request; the session's id comes from the route.
/// </summary>
/// <param name="SessionId">The session's id, taken from the route.</param>
/// <param name="Email">The email address the organiser reaches the speaker at; no other speaker of the session may have it.</param>
/// <param name="GivenName">The speaker's given name.</param>
/// <param name="FamilyName">The speaker's family name.</param>
#region command
[RequiresPermission("sessions", "manage")]
public sealed record AddSpeakerCommand(
    SessionId SessionId,
    [property: PersonalData(PersonalDataCategory.Contact)] string Email,
    [property: PersonalData(PersonalDataCategory.Identity)] string GivenName,
    [property: PersonalData(PersonalDataCategory.Identity)] string FamilyName) : ICommand<Result<AddSpeakerResponse>>;
#endregion
