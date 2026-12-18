using System.Text.Json.Serialization;
using YAF.Application.Jobs;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Cancels the open registrations of a session Catalog cancelled, one job each (16 §1.1, §3 job fan-out; 07 §1). The consumer of
/// <c>SessionCancelledV2</c> schedules it; it runs in the session's tenant as the service's system principal, with whoever cancelled the
/// session as initiator, and schedules <see cref="CancelRegistrationOfCancelledSession"/> for each registration still pending or confirmed.
/// </summary>
/// <param name="SessionId">The cancelled session's id, as a plain <see cref="Guid"/>: a job's payload is stored as JSON, and the handler turns it
/// into Registrations' own <see cref="Domain.Registrations.SessionId"/>.</param>
[Job("registrations.cancel-registrations-for-session")]
internal sealed record CancelRegistrationsForSession(Guid SessionId) : IJob;

// The serializer metadata of the two jobs, which the scheduler and the runner read from the job type's assembly (07 §1).
[JsonSerializable(typeof(CancelRegistrationsForSession))]
[JsonSerializable(typeof(CancelRegistrationOfCancelledSession))]
internal sealed partial class CancelForSessionJobsContext : JsonSerializerContext;
