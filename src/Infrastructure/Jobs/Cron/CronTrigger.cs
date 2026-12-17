using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;

namespace YAF.Infrastructure.Jobs.Cron;

// The cron trigger of a host (07 §3; plan 0032, "Cron" and T28). It opens one scope for its lifetime, as Principal.System("cron-trigger"), and
// one standing cross-tenant elevation in it (elevation.started once, at start), because the job row of an occurrence has no tenant. On each
// tick it reads IOptionsMonitor<CronOptions>.CurrentValue, so a reloaded schedule, time zone or Enabled holds from that tick, and for each
// enabled cron job with a schedule it records the occurrences after the last recorded one through DueOccurrences: the latest within
// Cron:CatchUpWindow is triggered, as one transaction of the store with its job row of queue cron, and the others are skipped. Of several
// instances the occurrence's key picks one winner; the loser writes nothing. A job with no recorded occurrence starts at the first one after
// this instance first saw it, so a first deploy triggers nothing from the past. After each occurrence it triggered it calls IJobSignal.Notify,
// since that transaction is the store's own, not a unit of work. It beats yaf.cron-trigger (07 §4) at least once per tick interval it started
// with, also when a reload lengthens the interval. A job whose store fails is logged by the exception's type only (12 §2 rule 3) and its name,
// each a property of its own, the jobs after it go on, and the next tick tries it again. Each attempt to trigger an occurrence is the span
// yaf.cron {JobName}, to which the job's own span is linked; the instance that wins counts what it triggered, and each instance counts the
// skipped occurrences its store wrote, as soon as it has written them (12 §4, §5; T65): it hands them over at most 500 per call, so that a
// failure leaves those written before it counted and logged (plan 0033, T3).
// No trigger runs in a migrator host, which does not resolve the registry either.
internal sealed partial class CronTrigger(IServiceProvider services, bool migrator) : BackgroundService
{
    private const string Origin = "cron-trigger";
    private const string Queue = "cron";

    // The most skipped occurrences handed to the store in one call, as many as it writes in one transaction.
    private const int SkippedBatch = 500;

    // Records an occurrence of the cron job at this instant, with its job row of queue cron, for JobsTestHooks (15 §3.2), in a standing scope of
    // its own: whatever the job's schedule, and also when it is disabled.
    internal async Task TriggerAsync(string name, CancellationToken ct)
    {
        var registry = services.GetRequiredService<CronRegistry>();
        var job = registry.Jobs.FirstOrDefault(job => job.Name == name)
            ?? throw new InvalidOperationException($"No cron job of this host is named {name}: register it in AddYafJobs.");
        await InStandingScopeAsync(
            scope => NewTick(scope, registry).TriggerAsync(job, scope.GetRequiredService<TimeProvider>().GetUtcNow(), ct), ct).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator)
        {
            return;
        }

        var registry = services.GetRequiredService<CronRegistry>();

        // The loop outlives a span the host was started in, which is therefore not the parent of the trigger's spans.
        Activity.Current = null;
        try
        {
            await InStandingScopeAsync(scope => LoopAsync(scope, registry, stoppingToken), stoppingToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops. Any other exception is logged here by its type, since the host would log its message.
            if (exception is not OperationCanceledException)
            {
                Log.Failed(services.GetRequiredService<ILogger<CronTrigger>>(), exception.GetType().ToString(), null, "the trigger has stopped");
            }
        }
    }

    private async Task InStandingScopeAsync(Func<IServiceProvider, Task> work, CancellationToken ct)
    {
        var scope = services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, ct).ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    await work(scope.ServiceProvider).ConfigureAwait(false);
                }
            }
        }
    }

    private static Tick NewTick(IServiceProvider scope, CronRegistry registry) => new(
        registry, scope.GetRequiredService<ICronOccurrenceStore>(), scope.GetRequiredService<IJobSignal>(),
        scope.GetRequiredService<IOptions<JobsOptions>>().Value.MaxAttempts, new JobsTelemetry(scope.GetRequiredService<IMeterFactory>()),
        scope.GetRequiredService<ILogger<CronTrigger>>());

    private static async Task LoopAsync(IServiceProvider scope, CronRegistry registry, CancellationToken ct)
    {
        var monitor = scope.GetRequiredService<IOptionsMonitor<CronOptions>>();
        var time = scope.GetRequiredService<TimeProvider>();
        var logger = scope.GetRequiredService<ILogger<CronTrigger>>();
        var tick = NewTick(scope, registry);
        var beat = monitor.CurrentValue.TickInterval;
        var heartbeat = scope.GetRequiredService<IHeartbeatRegistry>().Register($"yaf.{Origin}", beat);
        Log.Started(logger, beat);
        var due = time.GetUtcNow();
        while (true)
        {
            heartbeat.Beat();
            var now = time.GetUtcNow();
            var ticks = now >= due;
            var options = monitor.CurrentValue;
            if (ticks)
            {
                due = now + options.TickInterval;
            }

            // The wait starts before the tick, so that time which passes while it runs counts toward the next one.
            var wait = Task.Delay(due - now > beat ? beat : due - now, time, ct);
            if (ticks)
            {
                try
                {
                    await tick.RunAsync(options, now, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    Log.Failed(logger, exception.GetType().ToString(), null, "the next tick tries again");
                }
            }

            await wait.ConfigureAwait(false);
        }
    }

    private sealed class Tick(CronRegistry registry, ICronOccurrenceStore store, IJobSignal signal, int maxAttempts, JobsTelemetry telemetry,
                              ILogger logger)
    {
        // When this instance first saw each job that had no recorded occurrence.
        private readonly Dictionary<string, DateTimeOffset> _firstSeen = new(StringComparer.Ordinal);

        // A job whose store fails is logged by the exception's type and its name, and the jobs after it go on; it is tried again on the next
        // tick.
        public async Task RunAsync(CronOptions options, DateTimeOffset now, CancellationToken ct)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(options.TimeZone);
            foreach (var job in registry.Jobs)
            {
                try
                {
                    await RunAsync(job, options, zone, now, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    Log.Failed(logger, exception.GetType().ToString(), job.Name, "it is tried again on the next tick");
                }
            }
        }

        // An instant already recorded, as by a second call while a test's clock stands still, moves the occurrence to the next millisecond.
        public async Task TriggerAsync(CronJobRegistration job, DateTimeOffset now, CancellationToken ct)
        {
            var occurrence = now;
            while (!await TryTriggerAsync(job, occurrence, now, ct).ConfigureAwait(false))
            {
                occurrence = occurrence.AddMilliseconds(1);
            }
        }

        private async Task RunAsync(CronJobRegistration job, CronOptions options, TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
        {
            options.Jobs.TryGetValue(job.Name, out var configured);
            if (configured is { Enabled: false } || !CronSchedule.TryParse(configured?.Schedule ?? job.DefaultSchedule, out var schedule, out _))
            {
                return;
            }

            var last = await store.LastAsync(job.Name, ct).ConfigureAwait(false);
            if (last is null && _firstSeen.TryAdd(job.Name, now))
            {
                return;
            }

            var (trigger, skipped) = DueOccurrences.Between(schedule, zone, last ?? _firstSeen[job.Name], now, options.CatchUpWindow);
            await RecordSkippedAsync(job, skipped, ct).ConfigureAwait(false);

            if (trigger is { } occurrence)
            {
                if (!await TryTriggerAsync(job, occurrence, now, ct).ConfigureAwait(false))
                {
                    // Another instance has recorded the occurrence.
                    return;
                }

                signal.Notify();
            }
        }

        // Hands the store the skipped occurrences oldest first, at most SkippedBatch per call, and counts what each call wrote, so that the
        // batches written before a failure are counted and logged too (#1935 F1, #1936); a call that wrote none counts and logs nothing.
        private async Task RecordSkippedAsync(CronJobRegistration job, IReadOnlyList<DateTimeOffset> skipped, CancellationToken ct)
        {
            var written = 0;
            try
            {
                foreach (var batch in skipped.Chunk(SkippedBatch))
                {
                    var recorded = await store.RecordSkippedAsync(job.Name, batch, ct).ConfigureAwait(false);
                    if (recorded > 0)
                    {
                        telemetry.CronSkipped(job.Name, recorded);
                        written += recorded;
                    }
                }
            }
            finally
            {
                if (written > 0)
                {
                    Log.Skipped(logger, written, job.Name);
                }
            }
        }

        // Records the occurrence with its job row, which carries the trace of this attempt; false when another instance has recorded it.
        private async Task<bool> TryTriggerAsync(CronJobRegistration job, DateTimeOffset occurrence, DateTimeOffset now, CancellationToken ct)
        {
            var row = Row(job, occurrence, now);
            using var activity = JobsTelemetry.StartCron(row, Instant(occurrence));
            try
            {
                row = row with { TraceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null };
                if (!await store.TryTriggerAsync(job.Name, occurrence, row, ct).ConfigureAwait(false))
                {
                    return false;
                }
            }
            catch (Exception exception) when (!(exception is OperationCanceledException && ct.IsCancellationRequested))
            {
                activity?.SetStatus(ActivityStatusCode.Error);
                throw;
            }

            telemetry.CronTriggered(job.Name);
            return true;
        }

        private static string Instant(DateTimeOffset occurrence) =>
            occurrence.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        // The occurrence's job row of queue cron, without a tenant; its payload holds the occurrence the cron job is run for.
        private StoredJob Row(CronJobRegistration job, DateTimeOffset occurrence, DateTimeOffset now) => new(
            JobId.From(Guid.CreateVersion7(now)), null, job.Name, Queue,
            $"{{\"scheduledFor\":\"{Instant(occurrence)}\"}}", CorrelationId.New(), maxAttempts, now);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.CronTriggerStarted, EventName = nameof(TelemetryCatalog.CronTriggerStarted), Level = LogLevel.Information,
            Message = "The cron trigger started; it looks for due occurrences every {TickInterval}")]
        public static partial void Started(ILogger logger, TimeSpan tickInterval);

        [LoggerMessage(EventId = TelemetryCatalog.CronTriggerFailed, EventName = nameof(TelemetryCatalog.CronTriggerFailed), Level = LogLevel.Error,
            Message = "A tick of the cron trigger failed with {ExceptionType} for cron job {JobName}; {Then}")]
        public static partial void Failed(ILogger logger, string exceptionType, string? jobName, string then);

        [LoggerMessage(EventId = TelemetryCatalog.CronOccurrencesSkipped, EventName = nameof(TelemetryCatalog.CronOccurrencesSkipped), Level = LogLevel.Warning,
            Message = "{Count} missed occurrences of cron job {JobName} were recorded as skipped")]
        public static partial void Skipped(ILogger logger, int count, string jobName);
    }
}
