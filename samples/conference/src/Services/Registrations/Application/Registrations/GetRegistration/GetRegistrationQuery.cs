using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;

/// <summary>
/// Reads one registration: its ids, status and reason. A registration the caller cannot see, another tenant's among them, is not found.
/// </summary>
/// <param name="Id">The registration's id, a bare guid string in the route.</param>
[RequiresPermission("registrations", "view")]
public sealed record GetRegistrationQuery(RegistrationId Id) : IQuery<Result<GetRegistrationResponse>>;
