using Microsoft.Extensions.Logging;
using YAF.Application.Jobs;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Jobs;

// Settles what one run of a job came to (07 §1.1, "Outcomes"; 09 §8; plan 0032, T25), from the runner's standing scope under its elevation.
// A job without a tenant is completed here, after its handler's unit of work committed (Q2). Retry is a reschedule: pending again after the
// asked delay, attempts unchanged, so a job is never parked for asking to continue. Abandon fails the job without retry or parking. A payload
// string the input guard refused parks the job at once. Any other failure counts an attempt and returns the job to pending after the
// backoff of the outbox relay, exponential with full jitter; at the job's MaxAttempts it is parked, with the security event jobs.parked. A
// job claimed with its attempts at the limit, because its runs kept losing their claim, is parked without running (deviation 11). The store
// changes a row only while this runner still holds its claim, so a late outcome changes nothing; then the lost claim is logged (ClaimedJobStore)
// and nothing is recorded. The
// standing scope has one context, so its writes go through the gate one at a time; logs hold the exception's type or the error codes, never
// a message or a value (12 §2 rule 3). A failed attempt and a parked job are counted only once the store changed the row (T26).
internal sealed partial class JobFailures(IJobStore store, ISecurityEventRecorder recorder, TimeProvider time, SemaphoreSlim gate,
                                          JobsTelemetry telemetry, ILogger logger)
{
    // The last error of a job parked because its runs kept losing their claim: there is no exception and no error code.
    private const string ClaimExpired = "claim expired";
    private const string Retried = "it is retried after its backoff";
    private const string Abandoned = "it is not tried again";

    public async Task SettleAsync(StoredJob job, JobOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(outcome);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var now = time.GetUtcNow();
            var attempts = job.Attempts + 1;
            switch (outcome.Kind)
            {
                case JobOutcomeKind.Succeeded:
                    await store.CompleteAsync(job, CancellationToken.None).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.Retry:
                    await store.RescheduleAsync(job, now + outcome.RetryAfter, CancellationToken.None).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.Abandoned:
                    await FailAsync(job, JobStatus.Failed, attempts, now, outcome.LastError!, Abandoned).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.InvalidPayload:
                    await ParkAsync(job, attempts, outcome.LastError!, attempted: true).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.Failed when attempts >= job.MaxAttempts:
                    await ParkAsync(job, attempts, outcome.LastError!, attempted: true).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.Failed:
                    await FailAsync(job, JobStatus.Pending, attempts, now + Backoff.Delay(attempts), outcome.LastError!, Retried).ConfigureAwait(false);
                    break;
                case JobOutcomeKind.Completed:
                case JobOutcomeKind.ClaimLost:
                default:
                    // Completed in the handler's unit of work, or another run holds the row.
                    break;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ParkUnrunAsync(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await ParkAsync(job, job.Attempts, ClaimExpired, attempted: false).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task FailAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError, string then)
    {
        if (await store.RecordFailureAsync(job, status, attempts, notBefore, lastError, CancellationToken.None).ConfigureAwait(false))
        {
            telemetry.Failed(job);
            Log.Failed(logger, job.Id.ToString(), job.Name, lastError, attempts, then);
        }
    }

    // attempted: whether the job ran and failed this time, which counts as a failed attempt; a job parked unrun did not.
    private async Task ParkAsync(StoredJob job, int attempts, string lastError, bool attempted)
    {
        if (!await store.RecordFailureAsync(job, JobStatus.Parked, attempts, time.GetUtcNow(), lastError, CancellationToken.None).ConfigureAwait(false))
        {
            return;
        }

        if (attempted)
        {
            telemetry.Failed(job);
        }

        telemetry.Parked(job);

        recorder.Record(new SecurityEvent
        {
            Type = SecurityEventTypes.JobsParked,
            Severity = SecurityEventSeverity.Warning,
            Outcome = SecurityEventOutcome.Failure,
            Tenant = job.Tenant,
            Resource = job.Name,
            Reason = lastError,
        });
        Log.Parked(logger, job.Id.ToString(), job.Name, attempts, lastError);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.JobFailed, EventName = nameof(TelemetryCatalog.JobFailed), Level = LogLevel.Warning,
            Message = "Job {JobId} named {JobName} failed with {Error} on attempt {Attempts}; {Then}")]
        public static partial void Failed(ILogger logger, string jobId, string jobName, string error, int attempts, string then);

        [LoggerMessage(EventId = TelemetryCatalog.JobParked, EventName = nameof(TelemetryCatalog.JobParked), Level = LogLevel.Error,
            Message = "Job {JobId} named {JobName} is parked after {Attempts} attempts, the last with {Error}")]
        public static partial void Parked(ILogger logger, string jobId, string jobName, int attempts, string error);
    }
}
