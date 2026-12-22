namespace YAF.Application.Jobs;

/// <summary>
/// Marks a job: deferred work inside one bounded context, stored in the service's database in the scheduling transaction and run later by
/// the job runner, with retries (<c>07</c> §1). The type also carries a <see cref="JobAttribute"/>, whose name is stored on the row.
/// </summary>
/// <remarks>
/// A job is a record whose payload is ids and small values. It is stored as JSON and classified like any contract; a
/// <c>[SecretData]</c> member is refused. Its handler is an <see cref="IJobHandler{TJob}"/>, and it is scheduled through
/// <see cref="IJobScheduler"/>.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [Job("catalog.send-session-reminder")]
/// public sealed record SendSessionReminder(SessionId SessionId) : IJob;
/// </code>
/// </example>
public interface IJob;
