using System.Text.Json.Serialization;

namespace YAF.Samples.Conference.Contracts.Registrations;

/// <summary>
/// The source-generated JSON metadata of Registrations' contracts. It sets no options: the messaging runtime applies those of <c>06</c>
/// §5. Each new contract is added here.
/// </summary>
[JsonSerializable(typeof(ReserveSeatRequestedV1))]
[JsonSerializable(typeof(ReleaseSeatRequestedV1))]
internal sealed partial class RegistrationsContractsContext : JsonSerializerContext;
