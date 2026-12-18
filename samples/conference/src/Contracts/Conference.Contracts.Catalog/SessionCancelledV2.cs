using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>Catalog cancelled a session. The second version of <see cref="SessionCancelledV1"/>: it adds when the session was cancelled.</summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="CancelledAt">When the session was cancelled.</param>
[IntegrationEvent("conference.catalog.session-cancelled", version: 2)]
public sealed record SessionCancelledV2(Guid SessionId, DateTimeOffset CancelledAt) : IIntegrationEvent;
