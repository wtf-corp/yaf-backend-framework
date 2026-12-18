using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ReserveSeat;

/// <summary>
/// Reserves a seat in a session for a registration and answers Registrations' request. Only the service itself sends it, from a consumer; no
/// user may (06 §4).
/// </summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="RegistrationId">The id of the registration the seat is for.</param>
[SystemOnly]
public sealed record ReserveSeatCommand(SessionId SessionId, RegistrationId RegistrationId) : ICommand<Result>;
