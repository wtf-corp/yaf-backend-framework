using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>The id of a <see cref="Speaker"/>, assigned by the domain when the speaker is created.</summary>
[TypedId]
public readonly partial record struct SpeakerId;
