using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;

/// <summary>The outcome of <see cref="AddSpeakerCommand"/>.</summary>
/// <param name="Id">The id of the new speaker.</param>
public sealed record AddSpeakerResponse(SpeakerId Id);
