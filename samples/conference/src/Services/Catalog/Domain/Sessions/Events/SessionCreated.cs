using YAF.Domain.Events;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Events;

/// <summary>A session was created as a draft.</summary>
/// <param name="SessionId">The id of the new session.</param>
public sealed record SessionCreated(SessionId SessionId) : DomainEvent;
