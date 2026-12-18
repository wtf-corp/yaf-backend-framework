using System.Text.Json.Serialization;

namespace YAF.Samples.Conference.Contracts.Catalog;

/// <summary>
/// The source-generated JSON metadata of Catalog's contracts. It sets no options: the messaging runtime applies those of <c>06</c> §5.
/// Each new contract is added here.
/// </summary>
[JsonSerializable(typeof(SessionPublishedV1))]
[JsonSerializable(typeof(SeatReservedV1))]
[JsonSerializable(typeof(SeatReservationRejectedV1))]
[JsonSerializable(typeof(SessionCancelledV1))]
[JsonSerializable(typeof(SessionCancelledV2))]
internal sealed partial class CatalogContractsContext : JsonSerializerContext;
