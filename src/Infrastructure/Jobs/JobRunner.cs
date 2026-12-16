using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;

namespace YAF.Infrastructure.Jobs;

// The job runners of a host (07 §1.1; plan 0032, T23): one for each queue of Jobs:Queues, so default, cron and maintenance always and each
// further queue configured. Each runner opens one scope for its lifetime, as Principal.System("job-runner"), and one standing cross-tenant
// elevation in it (05 §4; elevation.started once per runner, at start), because it claims the rows of every tenant and of none. It claims a
// batch of its queue as job-runner:<queue>:<instance> and runs the claimed jobs one after another through JobExecution, each in a scope of its
// own whose context is built from the row, so a handler never sees the runner's elevation. A batch that claimed rows is followed by another
// claim at once; an empty one waits for the poll interval or the local signal, whichever comes first. It beats yaf.job-runner.<queue> (07 §4)
// on each cycle and after each job. A cycle whose store fails is logged by the exception's type only, since its message may hold a value of a
// row (12 §2 rule 3), and the next cycle claims again. Settling an outcome is T25's; the bound and the stop are T24's. No runner runs in a
// migrator host; any other host without an IJobStore fails its start (JobsRegistration).
internal sealed partial class JobRunner(IServiceProvider services, bool migrator) : BackgroundService
{
    private const string Origin = "job-runner";
    private const string Running = "the next run claims again";
    private const string Stopped = "the runner has stopped";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator)
        {
            return;
        }

        var queues = services.GetRequiredService<IOptions<JobsOptions>>().Value.Queues.Keys;
        var instance = Guid.CreateVersion7(services.GetRequiredService<TimeProvider>().GetUtcNow()).ToString("N");
        var runners = queues.Select(queue => RunAsync(queue, $"{Origin}:{queue}:{instance}", stoppingToken)).ToList();

        // A runner that faults faults the service at once, as the outbox relay does, rather than once the others have stopped.
        while (runners.Count > 0)
        {
            var ended = await Task.WhenAny(runners).ConfigureAwait(false);
            await ended.ConfigureAwait(false);
            runners.Remove(ended);
        }
    }

    private async Task RunAsync(string queue, string holder, CancellationToken stoppingToken)
    {
        try
        {
            var scope = services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
                using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
                {
                    var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, stoppingToken)
                        .ConfigureAwait(false);
                    await using (elevation.ConfigureAwait(false))
                    {
                        await LoopAsync(scope.ServiceProvider, queue, holder, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops. Any other exception is logged here by its type, since the host would log its message.
            if (exception is not OperationCanceledException)
            {
                Log.Failed(services.GetRequiredService<ILogger<JobRunner>>(), queue, exception.GetType().ToString(), Stopped);
            }
        }
    }

    private static async Task LoopAsync(IServiceProvider scope, string queue, string holder, CancellationToken stoppingToken)
    {
        var options = scope.GetRequiredService<IOptions<JobsOptions>>().Value;
        var time = scope.GetRequiredService<TimeProvider>();
        var signal = scope.GetRequiredService<JobSignal>();
        var logger = scope.GetRequiredService<ILogger<JobRunner>>();
        var cycle = new Cycle(
            scope.GetRequiredService<IJobStore>(),
            scope.GetRequiredService<JobExecution>(),
            new JobClaim(holder, queue, options.BatchSize, options.ClaimDuration),
            scope.GetRequiredService<IHeartbeatRegistry>().Register($"yaf.{Origin}.{queue}", options.PollInterval),
            logger);
        Log.Started(logger, queue, options.PollInterval);
        while (true)
        {
            // The poll and the wait for the signal start with the cycle, so that a signal given while it runs is not lost.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var poll = Task.Delay(options.PollInterval, time, wait.Token);
            var signalled = signal.WaitAsync(queue, wait.Token);
            bool more;
            do
            {
                more = await cycle.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            while (more && !poll.IsCompleted);

            await Task.WhenAny(poll, signalled).ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            await wait.CancelAsync().ConfigureAwait(false);
        }
    }

    private sealed class Cycle(IJobStore store, JobExecution execution, JobClaim claim, Heartbeat heartbeat, ILogger logger)
    {
        // Claims one batch and runs its jobs one after another; true when it claimed any, so that another claim follows at once.
        public async Task<bool> RunAsync(CancellationToken ct)
        {
            heartbeat.Beat();
            try
            {
                var batch = await store.ClaimAsync(claim, ct).ConfigureAwait(false);
                foreach (var job in batch)
                {
                    _ = await execution.RunAsync(job, ct).ConfigureAwait(false);
                    heartbeat.Beat();
                }

                return batch.Count > 0;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Log.Failed(logger, claim.Queue, exception.GetType().ToString(), Running);
                return false;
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
