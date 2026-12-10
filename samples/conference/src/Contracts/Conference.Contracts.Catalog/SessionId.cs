using YAF.Core.Ids;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>
/// The id of a session in Catalog's contracts. Catalog maps its own session id to it; on the wire it is the session's guid as a string.
/// </summary>
[TypedId]
public readonly partial record struct SessionId;
