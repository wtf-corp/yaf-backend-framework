using YAF.Core.Ids;

namespace YAF.Application.Jobs;

/// <summary>What <see cref="IJobAdmin"/> shows of one job. It never holds the job's payload.</summary>
/// <param name="Id">The job's id, which <see cref="IJobAdmin.RequeueAsync"/> and <see cref="IJobAdmin.CancelAsync"/> take.</param>
/// <param name="Tenant">The tenant the job runs in, or <see langword="null"/> for a job without one, such as a cron occurrence.</param>
/// <param name="Name">The job's name (<see cref="JobAttribute"/>).</param>
/// <param name="Queue">The queue the job runs on.</param>
/// <param name="Status">Where the job stands.</param>
/// <param name="Attempts">How many attempts have failed or lost their claim.</param>
/// <param name="MaxAttempts">After how many attempts the job is parked.</param>
/// <param name="NotBefore">The earliest time the job runs, or runs again.</param>
/// <param name="CreatedAt">When the job was scheduled.</param>
/// <param name="CompletedAt">When the job succeeded or failed, or <see langword="null"/> while it is not finished.</param>
/// <param name="LastError">
/// The last failure: the exception's type or the error codes, or the reason an operator cancelled the job; never a message or a value.
/// <see langword="null"/> when no attempt failed.
/// </param>
public sealed record JobInfo(JobId Id, TenantId? Tenant, string Name, string Queue, JobStatus Status, int Attempts, int MaxAttempts,
                             DateTimeOffset NotBefore, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt, string? LastError);
