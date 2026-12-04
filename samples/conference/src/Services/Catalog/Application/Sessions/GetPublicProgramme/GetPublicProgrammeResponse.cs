using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetPublicProgramme;

/// <summary>The outcome of <see cref="GetPublicProgrammeQuery"/>: one page of the programme.</summary>
/// <param name="Items">The published sessions of the page, in the programme's order.</param>
/// <param name="HasMore">Whether the programme holds sessions after this page.</param>
public sealed record GetPublicProgrammeResponse(IReadOnlyList<GetSessionResponse> Items, bool HasMore);
