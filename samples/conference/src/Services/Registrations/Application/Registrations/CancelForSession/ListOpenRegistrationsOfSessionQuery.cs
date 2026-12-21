using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Lists one page of the ids of a session's registrations that are still pending or confirmed, in order, for the fan-out that cancels them.
/// Only the service itself sends it, from <see cref="CancelRegistrationsForSession"/>; no user may (06 §4).
/// </summary>
/// <param name="SessionId">The session's id.</param>
/// <param name="After">The last id of the page before, or <see langword="null"/> for the first page.</param>
/// <param name="Limit">The most ids the page holds.</param>
[SystemOnly]
public sealed record ListOpenRegistrationsOfSessionQuery(SessionId SessionId, RegistrationId? After, int Limit)
    : IQuery<Result<IReadOnlyList<RegistrationId>>>;
