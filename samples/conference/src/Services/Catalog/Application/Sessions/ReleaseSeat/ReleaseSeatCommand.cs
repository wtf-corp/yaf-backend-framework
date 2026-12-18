using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ReleaseSeat;

/// <summary>
/// Releases the seat a registration holds in a session, the compensation of a registration that was cancelled. Only the service itself sends
/// it, from a consumer; no user may (06 §4).
/// </summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="RegistrationId">The id of the registration whose seat is released.</param>
[SystemOnly]
public sealed record ReleaseSeatCommand(SessionId SessionId, RegistrationId RegistrationId) : ICommand<Result>;
