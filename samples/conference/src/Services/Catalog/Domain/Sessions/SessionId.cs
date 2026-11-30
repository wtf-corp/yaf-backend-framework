using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>The id of a <see cref="Session"/>, assigned by the domain when the session is created.</summary>
[TypedId]
public readonly partial record struct SessionId;
