using YAF.Application.Jobs;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Cancels one registration of a cancelled session (16 §1.1). <see cref="CancelRegistrationsForSession"/> schedules it, so each registration
/// is cancelled, and retried, on its own.
/// </summary>
/// <param name="RegistrationId">The registration's id, as a plain <see cref="Guid"/>, which the handler turns into a
/// <see cref="Domain.Registrations.RegistrationId"/>.</param>
[Job("registrations.cancel-registration-of-cancelled-session")]
internal sealed record CancelRegistrationOfCancelledSession(Guid RegistrationId) : IJob;
