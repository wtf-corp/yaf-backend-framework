using System.Text.Json.Serialization;
using YAF.Application.Jobs;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;

/// <summary>
/// Reminds the people of a session a day before it starts (07 §1). <c>PublishSession</c> schedules it in the publishing unit of work, so a
/// refused or rolled-back publication schedules nothing. It runs in the tenant of the session as the service's system principal, with the
/// publisher as initiator.
/// </summary>
/// <param name="SessionId">The session's id, as a plain <see cref="Guid"/>: a job's payload is stored as JSON, and the handler turns it into the
/// domain's <see cref="Domain.Sessions.SessionId"/>.</param>
#region job
[Job("catalog.send-session-reminder")]
internal sealed record SendSessionReminder(Guid SessionId) : IJob;
#endregion

// The serializer metadata of Catalog's jobs, which the scheduler and the runner read from the job type's assembly (07 §1).
[JsonSerializable(typeof(SendSessionReminder))]
internal sealed partial class CatalogJobsContext : JsonSerializerContext;
