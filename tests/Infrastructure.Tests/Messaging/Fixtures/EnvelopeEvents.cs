using System.Text.Json.Serialization;
using YAF.Core.Messaging;

namespace Infrastructure.Tests.Messaging.Fixtures;

// The integration event of the envelope tests (plan 0027, T14) and the source-generated context of its assembly, as a contracts assembly
// declares them. The context sets no options: the serializer applies those of 06 §5.
[IntegrationEvent("tests.room-booked", 1)]
internal sealed record RoomBookedV1(string Room, int Seats, RoomKind Kind, DateTimeOffset StartsAt) : IIntegrationEvent;

internal enum RoomKind
{
    Hall,
    Workshop,
}

[JsonSerializable(typeof(RoomBookedV1))]
internal sealed partial class EnvelopeEventsContext : JsonSerializerContext;
