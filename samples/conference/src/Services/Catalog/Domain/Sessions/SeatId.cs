using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>The id of a <see cref="Seat"/>, assigned by the domain when the seat is reserved.</summary>
[TypedId]
public readonly partial record struct SeatId;
