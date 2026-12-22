using YAF.Application.Jobs;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Cancels one registration of a cancelled session (16 §1.1). <see cref="CancelRegistrationsForSession"/> schedules it, so each registration
/// is cancelled, and retried, on its own.
/// </summary>
/// <param name="RegistrationId">The registration's id, typed as the domain's <see cref="Domain.Registrations.RegistrationId"/>: the payload
/// stores it as the guid's string, through <see cref="YAF.Core.Ids.TypedIdJsonConverter{TId}"/>.</param>
[Job("registrations.cancel-registration-of-cancelled-session")]
public sealed record CancelRegistrationOfCancelledSession(RegistrationId RegistrationId) : IJob;
