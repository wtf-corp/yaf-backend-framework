using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Jobs;

// The heartbeat of the claims of one job runner (07 §1.1; plan 0032, "Claims", T66): every third of Jobs:ClaimDuration it extends the claims
// of the jobs whose handlers run, through the runner's gate, since the standing scope has one context. An extension whose store fails is
// logged by the exception's type only (12 §2 rule 3) and the next beat tries again, so a claim outlives two failed beats; a claim that expired
// and that nobody took yet is held again by the next beat. It extends the claims the runner keeps for jobs whose earlier run goes on too, so
// such a row is not taken over at each expiry, each taking an attempt (plan 0034, T15; the owner's decision on #1858). Cancelling ends it,
// also while it waits for the gate or the store.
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
                IReadOnlyCollection<StoredJob> held = [.. running.Held, .. running.Kept];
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
