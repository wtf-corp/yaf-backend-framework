using YAF.Core.Classification;
using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>Catalog published a session: it is in the programme and open for registration.</summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="Title">The title, as the published programme shows it.</param>
/// <param name="StartsAt">When the session starts; <see langword="null"/> while it has no schedule.</param>
/// <param name="Capacity">How many attendees fit.</param>
[IntegrationEvent("conference.catalog.session-published", version: 1)]
public sealed record SessionPublishedV1(
    SessionId SessionId,
    [property: PublicData] string Title,
    DateTimeOffset? StartsAt,
    int Capacity) : IIntegrationEvent;
