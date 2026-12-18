using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>Catalog reserved a seat in a session for a registration.</summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="RegistrationId">The id of Registrations' registration the seat is for.</param>
[IntegrationEvent("conference.catalog.seat-reserved", version: 1)]
public sealed record SeatReservedV1(Guid SessionId, Guid RegistrationId) : IIntegrationEvent;
