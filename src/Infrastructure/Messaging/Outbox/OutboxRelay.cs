using System.Diagnostics.Metrics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging.Health;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Outbox;

// The host's one outbox relay (06 §3.1 steps 1–3, wake-up; deviation 16 of plan 0027). It opens one scope for its lifetime, as
// Principal.System("outbox-relay"), and one standing cross-tenant elevation in it (05 §4; elevation.started once, at start), because it reads
// the rows of every tenant. It claims a batch, restores each payload, publishes it through the host's transport, awaits the broker's
// confirmation and only then marks the row published. A batch that was full or published or parked a row is followed by another claim at
// once, so a burst under one key, of which a claim takes one row at a time, does not wait for polls (plan 0029, T2); a batch that settled
// nothing waits for the poll interval or the local signal, whichever comes first, so failing rows make no hot loop. It beats
// yaf.outbox-relay (07 §4) on each cycle and after each row.
// A row whose payload does not open or whose publish fails is a failed attempt, claimed again after its backoff (step 3; the one layer of
// retries, 12 §7) and parked with outbox.parked at Outbox:MaxAttempts (step 4). Logs hold an exception's type only, since its message may hold a value of a
// row. It does not run in a migrator host nor in a host without an outbox store. A cycle whose store fails is logged and the next claims again.
// Each publish is a span send {topic} linked to the trace that wrote the row, with the row's correlation id through YafActivity; the rows published, failed and parked are counted by type, and
// the backlog is measured for the gauges once the cycles of a wake-up are done, and at the latest each poll interval (12 §4, §5; 06 §3.1,
// metrics). When the host stops it claims no more and releases the claims it holds, so that another relay takes the rows at once rather
// than when their claims expire (06 §7); an exception while it stops is logged by its type, as OutboxRelayFailed, and does not reach the
// host.
internal sealed partial class OutboxRelay(IServiceProvider services, bool migrator) : BackgroundService
{
    private const string Origin = "outbox-relay";
    private const string HeartbeatName = "yaf.outbox-relay";
    private const string Running = "the next run claims again";
    private const string Stopped = "the relay has stopped";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator || !services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IOutboxStore)))
        {
            return;
        }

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
                        await RelayAsync(scope.ServiceProvider, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops; the relay has released its claims. Any other exception is logged here by its type, since the host would log its
            // message, which may hold a value of a row (12 §2 rule 3).
            if (exception is not OperationCanceledException)
            {
                Log.Failed(services.GetRequiredService<ILogger<OutboxRelay>>(), exception.GetType().ToString(), Stopped);
            }
        }
    }

    private static async Task RelayAsync(IServiceProvider scope, CancellationToken stoppingToken)
    {
        var options = scope.GetRequiredService<IOptions<OutboxOptions>>().Value;
        var time = scope.GetRequiredService<TimeProvider>();
        var signal = scope.GetRequiredService<OutboxSignal>();
        var logger = scope.GetRequiredService<ILogger<OutboxRelay>>();
        var registry = scope.GetRequiredService<IntegrationEventRegistry>();
        var messaging = scope.GetRequiredService<IOptions<MessagingOptions>>().Value;
        var cycle = new Cycle(
            scope.GetRequiredService<IOutboxStore>(),
            scope.GetRequiredService<IMessageTransport>(),
            scope.GetRequiredService<PayloadProtection>(),
            scope.GetRequiredService<ISecurityEventRecorder>(),
            time,
            options.MaxAttempts,
            scope.GetRequiredService<IHeartbeatRegistry>().Register(HeartbeatName, options.PollInterval),
            new OutboxClaim($"{Origin}:{Guid.CreateVersion7(time.GetUtcNow()):N}", options.BatchSize, options.ClaimDuration)
            {
                SkipAndContinueTypes = registry.EventTypes.Where(entry => entry.OnParkedWith(options) == OnParked.SkipAndContinue)
                    .Select(entry => entry.WireName).ToHashSet(StringComparer.Ordinal),
            },
            new MessagingTelemetry(scope.GetRequiredService<IMeterFactory>(), time, messaging.Service!),
            scope.GetRequiredService<OutboxBacklogMonitor>(),
            scope.GetRequiredService<YafActivity>(),
            $"{messaging.App}.{messaging.Service}.events",
            logger);
        Log.Started(logger, options.PollInterval);
        try
        {
            await LoopAsync(cycle, options.PollInterval, time, signal, stoppingToken).ConfigureAwait(false);
        }
        finally
        {
            await cycle.ReleaseAsync().ConfigureAwait(false);
        }
    }

    private static async Task LoopAsync(Cycle cycle, TimeSpan pollInterval, TimeProvider time, OutboxSignal signal, CancellationToken stoppingToken)
    {
        while (true)
        {
            // The poll starts with the cycle, so a long cycle is followed by the next one at once. A drain ends when its poll interval has passed,
            // so that the backlog is measured while a steady flow keeps it going.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var poll = Task.Delay(pollInterval, time, wait.Token);
            var signalled = signal.WaitAsync(wait.Token);
            bool more;
            do
            {
                more = await cycle.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            while (more && !poll.IsCompleted);

            await cycle.MeasureAsync(stoppingToken).ConfigureAwait(false);
            await Task.WhenAny(poll, signalled).ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            await wait.CancelAsync().ConfigureAwait(false);
        }
    }

    private sealed class Cycle(
        IOutboxStore store, IMessageTransport transport, PayloadProtection protection, ISecurityEventRecorder recorder, TimeProvider time,
        int maxAttempts, Heartbeat heartbeat, OutboxClaim claim, MessagingTelemetry telemetry, OutboxBacklogMonitor monitor, YafActivity yafActivity,
        string topic, ILogger logger)
    {
        // Claims, publishes and marks one batch; true when the batch was full or published or parked a row, so that another claim follows at once.
        public async Task<bool> RunAsync(CancellationToken ct)
        {
            heartbeat.Beat();
            try
            {
                var batch = await store.ClaimAsync(claim, ct).ConfigureAwait(false);
                var settled = false;
                foreach (var row in batch)
                {
                    byte[]? body = null;
                    Exception? failure = null;
                    using (var activity = MessagingTelemetry.StartSend(row, topic, transport.Name, yafActivity))
                    {
                        try
                        {
                            body = protection.Restore(row);
                            var message = new OutgoingMessage(row.Id.ToString(), row.Type, body)
                            {
                                // A key orders the events of one tenant (06 §3.1): the transport gets "<tenant id>:<key>".
                                PartitionKey = row.PartitionKey is null ? null : row.TenantId + ":" + row.PartitionKey,
                                DeduplicationId = row.DeduplicationId,
                            };
                            await transport.PublishAsync(message, ct).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
                        {
                            MessagingTelemetry.Failed(activity, exception);
                            failure = exception;
                        }
                    }

                    if (failure is not null)
                    {
                        settled |= await RecordFailureAsync(row, body, failure, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        telemetry.Published(row.Type);
                        await store.MarkPublishedAsync(row.Id, ct).ConfigureAwait(false);
                        settled = true;
                    }

                    heartbeat.Beat();
                }

                return batch.Count >= claim.BatchSize || settled;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Log.Failed(logger, exception.GetType().ToString(), Running);
                return false;
            }
        }

        // Measures the backlog for the gauges yaf.outbox.pending and yaf.outbox.lag and for readiness (OutboxHealthCheck); they keep the last
        // measurement when this one fails.
        public async Task MeasureAsync(CancellationToken ct)
        {
            try
            {
                var backlog = await store.MeasureAsync(ct).ConfigureAwait(false);
                telemetry.Measured(backlog);
                monitor.Record(backlog);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Log.Failed(logger, exception.GetType().ToString(), Running);
            }
        }

        // Clears the claims of this relay; the host is stopping, so the write is not cancelled.
        public async Task ReleaseAsync()
        {
            try
            {
                await store.ReleaseClaimsAsync(claim.Holder, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.Failed(logger, exception.GetType().ToString(), Stopped);
            }
        }

        // 06 §3.1 steps 3–4: attempts + 1, not_before after the backoff, last_error; parked at the attempt limit. True when the row was parked.
        private async Task<bool> RecordFailureAsync(OutboxMessage row, byte[]? body, Exception exception, CancellationToken ct)
        {
            var attempts = row.Attempts + 1;
            var park = attempts >= maxAttempts;
            var notBefore = time.GetUtcNow() + Backoff.Delay(attempts);
            var type = exception.GetType().ToString();
            await store.RecordFailureAsync(row.Id, attempts, notBefore, LastError(type, exception.Message, row.Envelope, body), park, ct)
                .ConfigureAwait(false);
            telemetry.Failed(row.Type);
            if (!park)
            {
                Log.PublishFailed(logger, row.Id.ToString(), row.Type, attempts, type);
                return false;
            }

            telemetry.Parked(row.Type);
            recorder.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.OutboxParked,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Failure,
                Tenant = row.TenantId,
                Resource = row.Type,
                Reason = type,
            });
            Log.Parked(logger, row.Id.ToString(), row.Type, attempts, type);
            return true;
        }

        // The exception's type and message, with the stored and the published envelope taken out, cut to 1 000 characters.
        private static string LastError(string type, string message, string envelope, byte[]? body)
        {
            var text = new StringBuilder($"{type}: {message}").Replace(envelope, "[envelope]");
            text.Replace(body is null ? envelope : Encoding.UTF8.GetString(body), "[envelope]");
            return text.ToString(0, Math.Min(text.Length, 1000));
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.OutboxRelayStarted, EventName = nameof(TelemetryCatalog.OutboxRelayStarted), Level = LogLevel.Information,
            Message = "The outbox relay started; it polls every {PollInterval} and on a local signal")]
        public static partial void Started(ILogger logger, TimeSpan pollInterval);

        [LoggerMessage(EventId = TelemetryCatalog.OutboxPublishFailed, EventName = nameof(TelemetryCatalog.OutboxPublishFailed), Level = LogLevel.Warning,
            Message = "Publishing outbox message {MessageId} of type {EventType} failed with {ExceptionType} on attempt {Attempts}; it is retried")]
        public static partial void PublishFailed(ILogger logger, string messageId, string eventType, int attempts, string exceptionType);

        [LoggerMessage(EventId = TelemetryCatalog.OutboxRowParked, EventName = nameof(TelemetryCatalog.OutboxRowParked), Level = LogLevel.Error,
            Message = "Outbox message {MessageId} of type {EventType} is parked after {Attempts} failed attempts, the last with {ExceptionType}")]
        public static partial void Parked(ILogger logger, string messageId, string eventType, int attempts, string exceptionType);

        [LoggerMessage(EventId = TelemetryCatalog.OutboxRelayFailed, EventName = nameof(TelemetryCatalog.OutboxRelayFailed), Level = LogLevel.Error,
            Message = "A run of the outbox relay failed with {ExceptionType}; {Then}")]
        public static partial void Failed(ILogger logger, string exceptionType, string then);
    }
}
