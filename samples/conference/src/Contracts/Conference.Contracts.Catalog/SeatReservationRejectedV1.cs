using YAF.Core.Classification;
using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>Catalog refused to reserve a seat in a session for a registration.</summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="RegistrationId">The id of Registrations' registration the seat was asked for.</param>
/// <param name="Reason">The error code of the refusal, from Catalog's error catalogue.</param>
[IntegrationEvent("conference.catalog.seat-reservation-rejected", version: 1)]
public sealed record SeatReservationRejectedV1(
    Guid SessionId,
    Guid RegistrationId,
    [property: PublicData] string Reason) : IIntegrationEvent;
