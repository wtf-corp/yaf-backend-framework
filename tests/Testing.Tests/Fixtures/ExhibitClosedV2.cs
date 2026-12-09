using System.Text.Json.Serialization;
using YAF.Core.Classification;
using YAF.Core.Messaging;

namespace Testing.Tests.Fixtures;

// A second contract for ContractAssertTests: a nullable reference member, and a member renamed on the wire.
[IntegrationEvent("testing.exhibit-closed", version: 2)]
internal sealed record ExhibitClosedV2(
    BookingId BookingId,
    [property: InternalData] string Reason,
    [property: InternalData] string? Note,
    [property: JsonPropertyName("closed")] DateTimeOffset ClosedAt) : IIntegrationEvent;
