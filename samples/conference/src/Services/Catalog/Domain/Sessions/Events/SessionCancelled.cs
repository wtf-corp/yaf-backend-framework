using YAF.Domain.Events;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Events;

/// <summary>A published session was cancelled.</summary>
/// <param name="SessionId">The id of the cancelled session.</param>
public sealed record SessionCancelled(SessionId SessionId) : DomainEvent;
