using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Registrations;

/// <summary>Registrations asks Catalog to reserve a seat in a session for a registration.</summary>
/// <param name="SessionId">The id of Catalog's session.</param>
/// <param name="RegistrationId">The id of the registration the seat is for.</param>
[IntegrationEvent("conference.registrations.reserve-seat-requested", version: 1)]
public sealed record ReserveSeatRequestedV1(Guid SessionId, Guid RegistrationId) : IIntegrationEvent;
