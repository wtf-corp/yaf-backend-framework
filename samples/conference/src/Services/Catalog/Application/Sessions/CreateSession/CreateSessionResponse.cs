using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

/// <summary>The outcome of <see cref="CreateSessionCommand"/>.</summary>
/// <param name="Id">The id of the new session.</param>
public sealed record CreateSessionResponse(SessionId Id);
