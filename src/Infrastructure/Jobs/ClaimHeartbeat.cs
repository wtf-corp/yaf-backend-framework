using Microsoft.Extensions.Logging;
using YAF.Application.Jobs;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Jobs;

// The heartbeat of the claims of one job runner (07 §1.1; plan 0032, "Claims", T66): every third of Jobs:ClaimDuration it extends the claims
// of the jobs whose handlers run, through the runner's gate, since the standing scope has one context. An extension whose store fails is
// logged by the exception's type only (12 §2 rule 3) and the next beat tries again, so a claim outlives two failed beats; a claim that expired
// and that nobody took yet is held again by the next beat. Cancelling ends it, also while it waits for the gate or the store.
internal sealed partial class ClaimHeartbeat(IJobStore store, RunningJobs running, SemaphoreSlim gate, string queue, TimeSpan claimDuration,
                                             TimeProvider time, ILogger logger)
{
    // A timer's period is at least a millisecond.
    private static readonly TimeSpan s_shortest = TimeSpan.FromMilliseconds(1);

    public async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(claimDuration / 3 > s_shortest ? claimDuration / 3 : s_shortest, time);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Read under the gate, so that a job settled while the beat waited is no longer among them.
                var held = running.Held;
                if (held.Count > 0)
                {
                    await store.ExtendClaimsAsync(held, claimDuration, ct).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                HeartbeatLog.JobRunnerFailed(logger, queue, exception.GetType().ToString());
            }
            finally
            {
                gate.Release();
            }
        }
    }

    // Without EventName, as in ApiKeyAuthenticationHandler: the logging generator takes one explicit JobRunnerFailed in the assembly
    // (LOGGEN027), which JobRunner has. The name defaults to the method's, so the event is 5017 JobRunnerFailed all the same.
    private static partial class HeartbeatLog
    {
        [LoggerMessage(EventId = TelemetryCatalog.JobRunnerFailed, Level = LogLevel.Error,
            Message = "The heartbeat of the claims of queue {Queue} failed with {ExceptionType}; the next beat tries again")]
        public static partial void JobRunnerFailed(ILogger logger, string queue, string exceptionType);
    }
}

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
