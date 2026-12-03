using YAF.Domain.Events;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions.Events;

/// <summary>A draft session was published.</summary>
/// <param name="SessionId">The id of the published session.</param>
public sealed record SessionPublished(SessionId SessionId) : DomainEvent;
