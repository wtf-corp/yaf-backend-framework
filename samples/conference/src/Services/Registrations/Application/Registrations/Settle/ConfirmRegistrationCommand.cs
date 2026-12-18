using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Confirms a pending registration once Catalog reserved its seat. Only the service itself sends it, from its process manager; no user may
/// (04 §9, 06 §4). A registration that is no longer pending is left as it is, and the command succeeds, so that a repeated answer is harmless.
/// </summary>
/// <param name="Id">The registration's id.</param>
[SystemOnly]
public sealed record ConfirmRegistrationCommand(RegistrationId Id) : ICommand<Result>;
