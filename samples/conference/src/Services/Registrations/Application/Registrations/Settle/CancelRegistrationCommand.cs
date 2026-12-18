using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Cancels a pending or confirmed registration, when its seat was not reserved in time or its session was cancelled. Only the service itself
/// sends it, from its process manager or a job; no user may (04 §9, 06 §4). A registration already rejected or cancelled is left as it is,
/// with its first reason, and the command succeeds.
/// </summary>
/// <param name="Id">The registration's id.</param>
/// <param name="Reason">The code of why; an error code is public.</param>
[SystemOnly]
public sealed record CancelRegistrationCommand(RegistrationId Id, [property: PublicData] string Reason) : ICommand<Result>;
