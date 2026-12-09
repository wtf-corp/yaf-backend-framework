using YAF.Core.Classification;
using YAF.Core.Messaging;

namespace Testing.Tests.Fixtures;

// A contract for ContractAssertTests. The members are declared out of the order of their lines: the file orders them by JSON name.
[IntegrationEvent("testing.exhibit-booked", version: 1)]
internal sealed record ExhibitBookedV1(
    BookingId BookingId,
    [property: PublicData] string Title,
    int Capacity,
    DateTimeOffset? OpensAt,
    [property: PersonalData(PersonalDataCategory.Contact)] string ContactEmail) : IIntegrationEvent;
