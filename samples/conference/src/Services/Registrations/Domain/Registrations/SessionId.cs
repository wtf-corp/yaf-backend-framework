using YAF.Core.Ids;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

/// <summary>
/// The id of the session a <see cref="Registration"/> is for. The session belongs to Catalog; this domain holds its id only, as its own typed
/// id, because a domain references no other context.
/// </summary>
[TypedId]
public readonly partial record struct SessionId;
