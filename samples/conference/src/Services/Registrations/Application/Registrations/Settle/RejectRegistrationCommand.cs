using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Rejects a pending registration once Catalog refused its seat. Only the service itself sends it, from its process manager; no user may
/// (04 §9, 06 §4). A registration that is no longer pending is left as it is, and the command succeeds, so that a repeated answer is harmless.
/// </summary>
/// <param name="Id">The registration's id.</param>
/// <param name="Reason">The code of why, the error code of the refused reservation.</param>
[SystemOnly]
public sealed record RejectRegistrationCommand(RegistrationId Id, string Reason) : ICommand<Result>;
