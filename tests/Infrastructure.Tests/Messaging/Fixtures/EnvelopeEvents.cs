using System.Text.Json.Serialization;
using YAF.Core.Ids;
using YAF.Core.Messaging;

namespace Infrastructure.Tests.Messaging.Fixtures;

// The integration events of the envelope tests (plan 0027, T14) and the source-generated context of its assembly, as a contracts assembly
// declares them. The context sets no options: the serializer applies those of 06 §5.
[IntegrationEvent("tests.room-booked", 1)]
internal sealed record RoomBookedV1(string Room, int Seats, RoomKind Kind, DateTimeOffset StartsAt) : IIntegrationEvent;

// Its typed id is declared in the assembly of its context, as a contract's is: the System.Text.Json generator does not see what the typed-id
// generator adds to it.
[IntegrationEvent("tests.seat-taken", 1)]
internal sealed record SeatTakenV1(SeatId Seat, SeatId? Previous, IReadOnlyList<SeatId> Neighbours) : IIntegrationEvent;

[TypedId]
internal readonly partial record struct SeatId;

internal enum RoomKind
{
    Hall,
    Workshop,
}

[JsonSerializable(typeof(RoomBookedV1))]
[JsonSerializable(typeof(SeatTakenV1))]
internal sealed partial class EnvelopeEventsContext : JsonSerializerContext;
