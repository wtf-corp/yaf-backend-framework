using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>Catalog cancelled a session. Published beside <see cref="SessionCancelledV2"/> until every consumer has moved to it.</summary>
/// <param name="SessionId">The session's id.</param>
[IntegrationEvent("conference.catalog.session-cancelled", version: 1)]
public sealed record SessionCancelledV1(Guid SessionId) : IIntegrationEvent;
