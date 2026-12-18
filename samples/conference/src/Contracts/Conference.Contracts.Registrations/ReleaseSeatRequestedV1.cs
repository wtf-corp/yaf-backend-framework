using YAF.Core.Messaging;

namespace YAF.Samples.Conference.Contracts.Registrations;

/// <summary>Registrations asks Catalog to release the seat a registration holds in a session, if it holds one.</summary>
/// <param name="SessionId">The id of Catalog's session.</param>
/// <param name="RegistrationId">The id of the registration whose seat is released.</param>
[IntegrationEvent("conference.registrations.release-seat-requested", version: 1)]
public sealed record ReleaseSeatRequestedV1(Guid SessionId, Guid RegistrationId) : IIntegrationEvent;
