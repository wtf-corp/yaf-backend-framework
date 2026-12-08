namespace YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;

/// <summary>The outcome of <see cref="ListSpeakersQuery"/>: one page of the session's speakers.</summary>
/// <param name="Items">The speakers of the page, ordered by family name and then by id.</param>
/// <param name="HasMore">Whether the session has speakers after this page.</param>
public sealed record ListSpeakersResponse(IReadOnlyList<SpeakerResponse> Items, bool HasMore);
