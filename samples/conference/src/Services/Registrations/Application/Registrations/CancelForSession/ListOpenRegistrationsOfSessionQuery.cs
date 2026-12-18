using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Lists the ids of a session's registrations that are still pending or confirmed, for the fan-out that cancels them. Only the service itself
/// sends it, from <see cref="CancelRegistrationsForSession"/>; no user may (06 §4).
/// </summary>
/// <param name="SessionId">The session's id.</param>
[SystemOnly]
public sealed record ListOpenRegistrationsOfSessionQuery(SessionId SessionId) : IQuery<Result<IReadOnlyList<RegistrationId>>>;
