using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>
/// The id of the registration a <see cref="Seat"/> is reserved for. The registration belongs to Registrations; this domain holds its id only,
/// as its own typed id, because a domain references no other context.
/// </summary>
[TypedId]
public readonly partial record struct RegistrationId;
