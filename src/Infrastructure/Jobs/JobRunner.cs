using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs.Health;

namespace YAF.Infrastructure.Jobs;

// The job runners of a host (07 §1.1; plan 0032, T23): one for each queue of Jobs:Queues, so default, cron and maintenance always and each
// further queue configured. Each runner opens one scope for its lifetime, as Principal.System("job-runner"), and one standing cross-tenant
// elevation in it (05 §4; elevation.started once per runner, at start), because it claims the rows of every tenant and of none. It claims a
// batch of its queue as job-runner:<queue>:<instance>, as many as it has free slots of the queue's MaxConcurrency and at most Jobs:BatchSize,
// and runs the claimed jobs side by side through RunningJobs and JobExecution, each in a scope of its own whose context is built from the row,
// so a handler never sees the runner's elevation (T24). A batch that claimed rows is followed by another claim at once, once a slot is free;
// an empty one waits for the poll interval or the local signal, whichever comes first. It beats yaf.job-runner.<queue> (07 §4) on each cycle,
// and once per poll interval while it waits for a free slot, since a runner whose slots its own handlers hold, each bounded by its timeout,
// is not stuck (plan 0034, T14); a loop that reaches neither stops beating. A cycle whose store fails is logged by the exception's type only,
// since its message may hold a value of a row (12 §2 rule 3), and the next cycle claims again. At stop a runner claims no more, waits for its
// running handlers until the host's shutdown timeout ends, then cancels them and releases the claims it still holds (T24), waiting for the
// release at most Jobs:ClaimDuration, after which a claim not released expires anyway; a release that gives up or fails is logged by type
// (plan 0034, T17). Each outcome is settled through JobFailures, and a job claimed with its attempts at its limit is parked unrun (T25); the
// claim, the settling and the release are the standing scope's writes, so they go through one gate; the gate, the standing scope and its
// elevation outlive the loop until the last run has ended, so a handler that outlived the shutdown timeout still settles (T17). A settling or a park whose store fails is logged by
// type, and the job's claim expires; a park that fails does not keep the rest of its batch from starting (plan 0034, T16).
// Beside its claims, each runner measures its queue for yaf.jobs.pending and yaf.jobs.lag once every poll interval, also while every slot
// stays taken (T26), and records it for readiness (T27); a failed measurement is logged by type and the next interval measures again. While
// handlers run, also during the stop, ClaimHeartbeat extends their claims; the outcome of a run whose claim was lost all the same is logged and
// dropped, and a runner that claims a job it still runs keeps that claim instead of running the job twice (T66), without a slot but extended
// by ClaimHeartbeat, and releases it once that run has ended, so the row does not lead the queue at each poll (plan 0034, T15). No runner
// runs in a migrator host; any other host without an IJobStore fails its start (JobsRegistration).
internal sealed partial class JobRunner(IServiceProvider services, bool migrator) : BackgroundService
{
    private const string Origin = "job-runner";
    private const string Running = "the next run claims again";
    private const string Stopped = "the runner has stopped";
    private const string Expires = "the job's claim expires and it is claimed again";
    private const string Remeasured = "the backlog is measured again after the poll interval";

    // Cancels the running handlers once the host's shutdown timeout ends; the stopping token only ends the claims.
    private readonly CancellationTokenSource _handlers = new();

    // For RunDueAsync: the cycle of each queue's runner, given once its first claim has ended, and how many runs have ended and were settled.
    private readonly ConcurrentDictionary<string, TaskCompletionSource<Cycle>> _cycles = new(StringComparer.Ordinal);
    private int _ended;

    // The handlers run on after the stop is asked until the token given here is cancelled, and the service ends only once the runners have
    // released the claims they still hold, so it waits for them past that token.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        var timeout = cancellationToken.Register(_handlers.Cancel);
        await using (timeout.ConfigureAwait(false))
        {
            await base.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    public override void Dispose()
    {
        _handlers.Cancel();
        _handlers.Dispose();
        base.Dispose();
    }

    // Runs every due job of every queue, also those the jobs schedule, and returns how many runs ended meanwhile (15 §3.2, JobsTestHooks). It
    // makes the host's own runners claim, rather than claim beside them, so a job is run once and each queue keeps its bound, and it waits for
    // what they run already. A store that fails throws here. Cancelling ends the wait, not the jobs.
    internal async Task<int> RunDueAsync(CancellationToken ct)
    {
        // Read before the first wait, so that a run that ends during it counts.
        var first = Volatile.Read(ref _ended);
        var ready = Task.WhenAll(services.GetRequiredService<IOptions<JobsOptions>>().Value.Queues.Keys.Select(queue => Ready(queue).Task));
        await Task.WhenAny(ready, ExecuteTask ?? Task.CompletedTask).WaitAsync(ct).ConfigureAwait(false);
        if (ExecuteTask is not { IsCompleted: false })
        {
            throw new InvalidOperationException("The job runners of this host do not run: start the host first; a migrator host has none.");
        }

        var cycles = await ready.ConfigureAwait(false);
        while (true)
        {
            // Nothing is left once a pass claims nothing and no run ended since it began: a run may have scheduled a job the pass missed.
            var before = Volatile.Read(ref _ended);
            var claimed = false;
            foreach (var cycle in cycles)
            {
                claimed |= await cycle.ClaimAsync(_handlers.Token, ct).ConfigureAwait(false);
            }

            await Task.WhenAll(cycles.Select(cycle => cycle.WhenAllEndedAsync(ct))).ConfigureAwait(false);
            var ended = Volatile.Read(ref _ended);
            if (!claimed && ended == before)
            {
                return ended - first;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator)
        {
            return;
        }

        var queues = services.GetRequiredService<IOptions<JobsOptions>>().Value.Queues.Keys;
        var instance = Guid.CreateVersion7(services.GetRequiredService<TimeProvider>().GetUtcNow()).ToString("N");
        var handlers = _handlers.Token;
        var telemetry = new JobsTelemetry(services.GetRequiredService<IMeterFactory>(), services.GetRequiredService<TimeProvider>());
        var runners = queues.Select(queue => RunAsync(queue, $"{Origin}:{queue}:{instance}", telemetry, handlers, stoppingToken)).ToList();

        // A runner that faults faults the service at once, as the outbox relay does, rather than once the others have stopped.
        while (runners.Count > 0)
        {
            var ended = await Task.WhenAny(runners).ConfigureAwait(false);
            await ended.ConfigureAwait(false);
            runners.Remove(ended);
        }
    }

    private async Task RunAsync(string queue, string holder, JobsTelemetry telemetry, CancellationToken handlers, CancellationToken stoppingToken)
    {
        // The scope, its execution context and its elevation end once the last run has ended, also one that outlived the shutdown timeout
        // and settles through them, without holding the stop for it.
        var logger = services.GetRequiredService<ILogger<JobRunner>>();
        var scope = services.CreateAsyncScope();
        IDisposable? context = null;
        IAsyncDisposable? elevation = null;
        var runs = Task.CompletedTask;
        try
        {
            try
            {
                var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
                context = scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed);
                elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, stoppingToken)
                    .ConfigureAwait(false);
                await LoopAsync(scope.ServiceProvider, queue, holder, telemetry, ended => runs = ended, handlers, stoppingToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (runs.IsCompleted)
                {
                    await EndAsync(scope, context, elevation).ConfigureAwait(false);
                }
                else
                {
                    _ = EndLaterAsync();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops. Any other exception is logged here by its type, since the host would log its message.
            if (exception is not OperationCanceledException)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Stopped);
            }
        }

        async Task EndLaterAsync()
        {
            try
            {
                await runs.ConfigureAwait(false);
                await EndAsync(scope, context, elevation).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Stopped);
            }
        }
    }

    // The elevation ends while the execution context is set, so that its end is recorded with the runner's actor, as it began.
    private static async Task EndAsync(AsyncServiceScope scope, IDisposable? context, IAsyncDisposable? elevation)
    {
        try
        {
            if (elevation is not null)
            {
                await elevation.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            context?.Dispose();
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    private TaskCompletionSource<Cycle> Ready(string queue) =>
        _cycles.GetOrAdd(queue, static _ => new TaskCompletionSource<Cycle>(TaskCreationOptions.RunContinuationsAsynchronously));

    // Hands ended a task that completes once the last run has ended, as the loop ends.
    private async Task LoopAsync(IServiceProvider scope, string queue, string holder, JobsTelemetry telemetry, Action<Task> ended,
                                 CancellationToken handlers, CancellationToken stoppingToken)
    {
        var options = scope.GetRequiredService<IOptions<JobsOptions>>().Value;
        var time = scope.GetRequiredService<TimeProvider>();
        var signal = scope.GetRequiredService<JobSignal>();
        var logger = scope.GetRequiredService<ILogger<JobRunner>>();
        var store = scope.GetRequiredService<IJobStore>();
        var gate = new SemaphoreSlim(1, 1);
        Task? abandoned = null;
        using var claiming = new SemaphoreSlim(1, 1);
        var settling = new ClaimedJobStore(store, logger);
        var failures = new JobFailures(settling, scope.GetRequiredService<ISecurityEventRecorder>(), time, gate, telemetry, logger);
        var running = new RunningJobs(options.Queues[queue].MaxConcurrency, scope.GetRequiredService<JobExecution>(), SettleAsync, ReleaseKeptAsync);
        var cycle = new Cycle(store, running, failures, gate, claiming, holder, queue, options,
            scope.GetRequiredService<IHeartbeatRegistry>().Register($"yaf.{Origin}.{queue}", options.PollInterval), telemetry,
            scope.GetRequiredService<JobsBacklogMonitor>(), logger);
        Log.Started(logger, queue, options.PollInterval);
        using var measuring = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var measurer = cycle.MeasureAsync(time, measuring.Token);

        // The claims are extended until the last handler has ended or the shutdown timeout ends.
        using var beating = CancellationTokenSource.CreateLinkedTokenSource(handlers);
        var beats = new ClaimHeartbeat(store, running, gate, queue, options.ClaimDuration, time, logger).RunAsync(beating.Token);
        try
        {
            while (true)
            {
                // The poll and the wait for the signal start with the cycle, so that a signal given while it runs is not lost.
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var poll = Task.Delay(options.PollInterval, time, wait.Token);
                var signalled = signal.WaitAsync(queue, wait.Token);
                bool more;
                do
                {
                    await cycle.WhenFreeAsync(time, stoppingToken).ConfigureAwait(false);
                    more = await cycle.RunAsync(handlers, stoppingToken).ConfigureAwait(false);
                    Ready(queue).TrySetResult(cycle);
                }
                while (more && !poll.IsCompleted);

                await Task.WhenAny(poll, signalled).ConfigureAwait(false);
                stoppingToken.ThrowIfCancellationRequested();
                await wait.CancelAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await measuring.CancelAsync().ConfigureAwait(false);
            await measurer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try
            {
                if (stoppingToken.IsCancellationRequested)
                {
                    await DrainAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                await beating.CancelAsync().ConfigureAwait(false);
                await beats.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                ended(DisposeTheGateAsync());
            }
        }

        // Once the last run has ended, also one that outlived the shutdown timeout, which still settles through the gate, and a release the
        // stop gave up on has ended, so that the scope ends after both.
        async Task DisposeTheGateAsync()
        {
            if (abandoned is not null)
            {
                await abandoned.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                gate.Release();
            }

            await running.WhenAllEndedAsync(CancellationToken.None).ConfigureAwait(false);
            gate.Dispose();
        }

        // Claims no more; waits for the running handlers until the shutdown timeout cancels them, then releases the claims still held or kept,
        // from the standing scope under its elevation, for at most Jobs:ClaimDuration. A release is not an attempt (07 §1.1).
        async Task DrainAsync()
        {
            try
            {
                await running.WhenAllEndedAsync(handlers).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (handlers.IsCancellationRequested)
            {
                // The shutdown timeout ended: the claims of the handlers that still run are released too.
            }

            IReadOnlyCollection<StoredJob> held = [.. running.Held, .. running.Kept];
            if (held.Count > 0)
            {
                using var bound = new CancellationTokenSource(options.ClaimDuration, time);
                try
                {
                    await ReleaseAsync(store, held, gate, release => abandoned = release, bound.Token).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    Log.Failed(logger, queue, exception.GetType().ToString(), Expires);
                }
            }
        }

        async Task SettleAsync(StoredJob job, JobOutcome outcome)
        {
            try
            {
                if (outcome.Kind == JobOutcomeKind.ClaimLost)
                {
                    settling.CompletionLost(job);
                }

                await failures.SettleAsync(job, outcome).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Expires);
            }
            finally
            {
                Interlocked.Increment(ref _ended);
            }
        }

        async Task ReleaseKeptAsync(StoredJob job)
        {
            try
            {
                await ReleaseAsync(store, [job], gate, static _ => { }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Expires);
            }
        }
    }

    // Cancelling ends the wait for the gate and for the store, also a store that does not heed the token; a call that goes on keeps the gate
    // and is handed to abandoned, so that no settle shares the store with it.
    private static async Task ReleaseAsync(IJobStore store, IReadOnlyCollection<StoredJob> jobs, SemaphoreSlim gate, Action<Task> abandoned,
                                           CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        Task? release = null;
        try
        {
            release = store.ReleaseClaimsAsync(jobs, ct).AsTask();
            await release.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (release is not { IsCompleted: false })
            {
                gate.Release();
            }
            else
            {
                abandoned(release);
            }
        }
    }

    private sealed class Cycle(IJobStore store, RunningJobs running, JobFailures failures, SemaphoreSlim gate, SemaphoreSlim claiming, string holder,
                               string queue, JobsOptions options, Heartbeat heartbeat, JobsTelemetry telemetry, JobsBacklogMonitor monitor,
                               ILogger logger)
    {
        public Task WhenAllEndedAsync(CancellationToken ct) => running.WhenAllEndedAsync(ct);

        // Waits until a slot is free and beats once per poll interval meanwhile. The next tick is set before the beat, so that it is set once
        // the beat is seen.
        public async Task WhenFreeAsync(TimeProvider time, CancellationToken ct)
        {
            var free = running.WhenFreeAsync(ct);
            while (!free.IsCompleted)
            {
                using var tick = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var next = Task.Delay(options.PollInterval, time, tick.Token);
                heartbeat.Beat();
                await Task.WhenAny(free, next).ConfigureAwait(false);
                await tick.CancelAsync().ConfigureAwait(false);
            }

            await free.ConfigureAwait(false);
        }

        // True when rows may be left, so that another claim follows at once.
        public async Task<bool> RunAsync(CancellationToken handlers, CancellationToken ct)
        {
            heartbeat.Beat();
            try
            {
                return await ClaimAsync(handlers, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Running);
                return false;
            }
        }

        // Claims as many jobs as slots are free, at most Jobs:BatchSize, and starts them, but parks a job whose attempts are at its limit, and
        // keeps the claim of a job whose earlier run goes on here, whose claim expired. True when it claimed any, or no slot was free, so rows
        // may be left. One call at a time, from the claim until its jobs have started, since RunDueAsync claims beside the loop.
        public async Task<bool> ClaimAsync(CancellationToken handlers, CancellationToken ct)
        {
            await claiming.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (running.Free == 0)
                {
                    return true;
                }

                var claim = new JobClaim(holder, queue, Math.Min(running.Free, options.BatchSize), options.ClaimDuration);
                IReadOnlyList<StoredJob> batch;
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    batch = await store.ClaimAsync(claim, ct).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }

                foreach (var job in batch)
                {
                    if (job.Attempts >= job.MaxAttempts)
                    {
                        await ParkAsync(job).ConfigureAwait(false);
                    }
                    else if (!running.KeepWhileItRuns(job))
                    {
                        running.Start(job, handlers);
                    }
                }

                return batch.Count > 0;
            }
            finally
            {
                claiming.Release();
            }
        }

        // Parks a job claimed at its limit; when the store fails, the job's claim expires and the next claim parks it, and the batch goes on.
        private async Task ParkAsync(StoredJob job)
        {
            try
            {
                await failures.ParkUnrunAsync(job).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(logger, queue, exception.GetType().ToString(), Expires);
            }
        }

        // Measures the queue after each poll interval until the runner stops, also while every slot stays taken; the gauges and readiness
        // keep the last measurement when one fails.
        public async Task MeasureAsync(TimeProvider time, CancellationToken ct)
        {
            while (true)
            {
                await Task.Delay(options.PollInterval, time, ct).ConfigureAwait(false);
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var backlog = await store.MeasureAsync(queue, ct).ConfigureAwait(false);
                    telemetry.Measured(queue, backlog);
                    monitor.Record(queue, backlog);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    Log.Failed(logger, queue, exception.GetType().ToString(), Remeasured);
                }
                finally
                {
                    gate.Release();
                }
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.JobRunnerStarted, EventName = nameof(TelemetryCatalog.JobRunnerStarted), Level = LogLevel.Information,
            Message = "The job runner of queue {Queue} started; it polls every {PollInterval} and on a local signal")]
        public static partial void Started(ILogger logger, string queue, TimeSpan pollInterval);

        [LoggerMessage(EventId = TelemetryCatalog.JobRunnerFailed, EventName = nameof(TelemetryCatalog.JobRunnerFailed), Level = LogLevel.Error,
            Message = "A run of the job runner of queue {Queue} failed with {ExceptionType}; {Then}")]
        public static partial void Failed(ILogger logger, string queue, string exceptionType, string then);
    }
}
