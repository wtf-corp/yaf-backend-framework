using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Health;

namespace YAF.Infrastructure.Workers;

// The singleton workers of a host (07 §4; plan 0032, T36), one loop each. A loop asks for its worker's lock every five seconds and, while it
// holds it, runs the worker with the worker's Interval between two runs. A stop or a lost lock cancels the run; the handle is disposed once the
// run has ended, so runs on one instance never overlap. A run that throws releases the lock, so another instance can try at once. Failures are
// logged by type only, since a message may hold personal data (12 §2 rule 3). The loop beats yaf.singleton.<name> while it waits, asks for the
// lock and runs the worker, so neither a long run nor an unreachable database stalls it; a run that blocks its thread, or goes on after it was
// cancelled, does. No worker runs in a migrator host; any other host without a lock fails its start (YafSingletonWorkerExtensions).
internal sealed partial class SingletonWorkerHost(IServiceProvider services, bool migrator) : BackgroundService
{
    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(5);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => migrator
        ? Task.CompletedTask
        : Task.WhenAll(services.GetServices<ISingletonWorker>().Select(worker => new Loop(worker, services).RunAsync(stoppingToken)));

    private sealed class Loop(ISingletonWorker worker, IServiceProvider services)
    {
        private readonly IDistributedLock _lock = services.GetRequiredService<IDistributedLock>();
        private readonly TimeProvider _time = services.GetRequiredService<TimeProvider>();
        private readonly ILogger _logger = services.GetRequiredService<ILogger<SingletonWorkerHost>>();
        private readonly Heartbeat _heartbeat = services.GetRequiredService<IHeartbeatRegistry>().Register($"yaf.singleton.{worker.Name}", s_tick);

        // When the last run on this instance ended; the Interval is kept also when the lock was lost or released in between.
        private long? _ended;

        public async Task RunAsync(CancellationToken stopping)
        {
            // A worker that blocks its thread blocks its own loop only.
            await Task.Yield();
            while (!stopping.IsCancellationRequested)
            {
                await GuardAsync(() => HoldAsync(stopping), "its lock could not be taken or released and is asked for again", stopping)
                    .ConfigureAwait(false);
                await PauseAsync(_time.GetTimestamp(), s_tick, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        // Asks for the lock once and, when it is given, runs the worker until the lock is lost, a run fails or the host stops.
        private async Task HoldAsync(CancellationToken stopping)
        {
            var asking = _lock.TryAcquireAsync(worker.Name, stopping).AsTask();
            await BeatUntilEndAsync(asking, stopping).ConfigureAwait(false);
            if (await asking.ConfigureAwait(false) is not { } handle)
            {
                return;
            }

            Log.Started(_logger, worker.Name, worker.Interval);
            using (var held = CancellationTokenSource.CreateLinkedTokenSource(handle.Lost, stopping))
            {
                await GuardAsync(() => RunWorkerAsync(held.Token), "it releases its lock and is tried again", held.Token).ConfigureAwait(false);
            }

            // Only Lost is a lost lock, in either lock mode; a stop is none (the owner's decision of 2026-12-17 on #1744).
            if (handle.Lost.IsCancellationRequested)
            {
                Log.LockLost(_logger, worker.Name);
            }

            await BeatUntilEndAsync(handle.DisposeAsync().AsTask(), CancellationToken.None).ConfigureAwait(false);
        }

        private async Task RunWorkerAsync(CancellationToken held)
        {
            while (true)
            {
                await PauseAsync(_ended, worker.Interval, held).ConfigureAwait(false);
                try
                {
                    await BeatUntilEndAsync(worker.RunAsync(held).AsTask(), held).ConfigureAwait(false);
                }
                finally
                {
                    _ended = _time.GetTimestamp();
                }
            }
        }

        // Beats at least once, and then on each tick until the pause after the given moment has passed.
        private async Task PauseAsync(long? since, TimeSpan pause, CancellationToken ct)
        {
            TimeSpan Left() => since is { } start ? pause - _time.GetElapsedTime(start) : TimeSpan.Zero;

            ct.ThrowIfCancellationRequested();
            _heartbeat.Beat();
            while (Left() is var left && left > TimeSpan.Zero)
            {
                await Task.Delay(left < s_tick ? left : s_tick, _time, ct).ConfigureAwait(false);
                _heartbeat.Beat();
            }
        }

        // Waits for the work to end, however long it takes, and beats on each tick until the token is cancelled.
        private async Task BeatUntilEndAsync(Task work, CancellationToken ct)
        {
            while (!work.IsCompleted && !ct.IsCancellationRequested)
            {
                _heartbeat.Beat();
                await work.WaitAsync(s_tick, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            await work.ConfigureAwait(false);
        }

        // Logs a failure and goes on; the cancellation by the token is none.
        private async Task GuardAsync(Func<Task> action, string then, CancellationToken ct)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The host stops or the lock is lost.
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(_logger, worker.Name, exception.GetType().ToString(), then);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.SingletonWorkerStarted, EventName = nameof(TelemetryCatalog.SingletonWorkerStarted),
            Level = LogLevel.Information, Message = "Singleton worker {WorkerName} took its lock and runs here, with {Interval} between its runs")]
        public static partial void Started(ILogger logger, string workerName, TimeSpan interval);

        [LoggerMessage(EventId = TelemetryCatalog.SingletonWorkerFailed, EventName = nameof(TelemetryCatalog.SingletonWorkerFailed),
            Level = LogLevel.Error, Message = "Singleton worker {WorkerName} failed with {ExceptionType}; {Then}")]
        public static partial void Failed(ILogger logger, string workerName, string exceptionType, string then);

        [LoggerMessage(EventId = TelemetryCatalog.SingletonWorkerLockLost, EventName = nameof(TelemetryCatalog.SingletonWorkerLockLost),
            Level = LogLevel.Warning, Message = "Singleton worker {WorkerName} lost its lock; its run is cancelled and it asks for the lock again")]
        public static partial void LockLost(ILogger logger, string workerName);
    }
}
