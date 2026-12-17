using Microsoft.Extensions.Logging;
using YAF.Application.Jobs;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Jobs;

// The runner's store as JobFailures settles through it: a settling that finds the claim lost changed nothing, so it is logged that the outcome
// of the run is dropped (07 §1.1). The outcome is named by its kind, the exception's type or the error codes, never a message or a value.
internal sealed partial class ClaimedJobStore(IJobStore store, ILogger logger) : IJobStore
{
    private const string Success = "success";
    private const string Retry = "retry";

    // For a job with a tenant, whose completion found the claim lost in the handler's unit of work, which rolled back.
    public void CompletionLost(StoredJob job) => Lost(job, Success);

    public bool TryAdd(StoredJob job) => store.TryAdd(job);

    public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct) => store.ClaimAsync(claim, ct);

    public bool Complete(StoredJob job) => store.Complete(job);

    public async ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) =>
        await store.CompleteAsync(job, ct).ConfigureAwait(false) || Lost(job, Success);

    public async ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                    CancellationToken ct) =>
        await store.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct).ConfigureAwait(false) || Lost(job, lastError);

    public async ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) =>
        await store.RescheduleAsync(job, notBefore, ct).ConfigureAwait(false) || Lost(job, Retry);

    public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
        store.ExtendClaimsAsync(jobs, duration, ct);

    public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => store.ReleaseClaimsAsync(jobs, ct);

    public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => store.MeasureAsync(queue, ct);

    public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => store.PurgeAsync(before, ct);

    // False, as the store reported.
    private bool Lost(StoredJob job, string outcome)
    {
        LostClaimLog.JobRunnerFailed(logger, job.Id.ToString(), job.Name, outcome);
        return false;
    }

    // Without EventName, as HeartbeatLog.
    private static partial class LostClaimLog
    {
        [LoggerMessage(EventId = TelemetryCatalog.JobRunnerFailed, Level = LogLevel.Warning,
            Message = "The claim of job {JobId} named {JobName} was lost while it ran; the outcome of that run, {Outcome}, is dropped")]
        public static partial void JobRunnerFailed(ILogger logger, string jobId, string jobName, string outcome);
    }
}
