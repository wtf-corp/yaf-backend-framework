using System.Text.Json.Serialization;
using YAF.Application.Jobs;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions;

/// <summary>
/// Closes the finished sessions of one tenant (07 §3). The cron job <see cref="CloseFinishedSessions"/> schedules it in each tenant that has
/// one; it runs in that tenant as the service's system principal. It carries nothing: the tenant is the row's.
/// </summary>
[Job("catalog.close-finished-sessions-of-tenant")]
internal sealed record CloseFinishedSessionsOfTenant : IJob;

// The serializer metadata of the job, which the scheduler and the runner read from the job type's assembly (07 §1).
[JsonSerializable(typeof(CloseFinishedSessionsOfTenant))]
internal sealed partial class CloseFinishedSessionsJobsContext : JsonSerializerContext;
