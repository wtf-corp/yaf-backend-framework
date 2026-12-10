using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Outbox;

// The host's one outbox relay (06 §3.1 steps 1–3, wake-up; deviation 16 of plan 0027). It opens one scope for its lifetime, as
// Principal.System("outbox-relay"), and one standing cross-tenant elevation in it (05 §4; elevation.started once, at start), because it reads
// the rows of every tenant. It claims a batch, restores each payload, publishes it through the host's transport, awaits the broker's
// confirmation and only then marks the row published. A full batch is followed by another claim at once; otherwise it waits for the poll
// interval or the local signal, whichever comes first. It beats yaf.outbox-relay (07 §4) on each cycle and after each row.
// It does not run in a migrator host nor in a host without an outbox store, and resolves nothing there. A cycle that fails is logged by the
// exception's type only, since the message of a store's or broker's exception may hold a value of a row, and the next cycle claims again;
// the rows of the failed cycle stay claimed until their claim expires (retries and parking: T19).
internal sealed partial class OutboxRelay(IServiceProvider services, bool migrator) : BackgroundService
{
    private const string Origin = "outbox-relay";
    private const string HeartbeatName = "yaf.outbox-relay";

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
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops; the rows still claimed are claimed again once their claim expires.
        }
    }

    private static async Task RelayAsync(IServiceProvider scope, CancellationToken stoppingToken)
    {
        var options = scope.GetRequiredService<IOptions<OutboxOptions>>().Value;
        var time = scope.GetRequiredService<TimeProvider>();
        var signal = scope.GetRequiredService<OutboxSignal>();
        var logger = scope.GetRequiredService<ILogger<OutboxRelay>>();
        var registry = scope.GetRequiredService<IntegrationEventRegistry>();
        var cycle = new Cycle(
            scope.GetRequiredService<IOutboxStore>(),
            scope.GetRequiredService<IMessageTransport>(),
            scope.GetRequiredService<PayloadProtection>(),
            scope.GetRequiredService<IHeartbeatRegistry>().Register(HeartbeatName, options.PollInterval),
            new OutboxClaim($"{Origin}:{Guid.CreateVersion7(time.GetUtcNow()):N}", options.BatchSize, options.ClaimDuration)
            {
                SkipAndContinueTypes = registry.EventTypes.Where(entry => entry.OnParkedWith(options) == OnParked.SkipAndContinue)
                    .Select(entry => entry.WireName).ToHashSet(StringComparer.Ordinal),
            },
            logger);
        Log.Started(logger, options.PollInterval);
        while (true)
        {
            // The poll starts with the cycle, so a long cycle is followed by the next one at once.
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var poll = Task.Delay(options.PollInterval, time, wait.Token);
            var signalled = signal.WaitAsync(wait.Token);
            bool full;
            do
            {
                full = await cycle.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            while (full);

            await Task.WhenAny(poll, signalled).ConfigureAwait(false);
            stoppingToken.ThrowIfCancellationRequested();
            await wait.CancelAsync().ConfigureAwait(false);
        }
    }

    private sealed class Cycle(
        IOutboxStore store, IMessageTransport transport, PayloadProtection protection, Heartbeat heartbeat, OutboxClaim claim, ILogger logger)
    {
        // Claims, publishes and marks one batch; true when the batch was full, so that another claim follows at once.
        public async Task<bool> RunAsync(CancellationToken ct)
        {
            heartbeat.Beat();
            try
            {
                var batch = await store.ClaimAsync(claim, ct).ConfigureAwait(false);
                foreach (var row in batch)
                {
                    var message = new OutgoingMessage(row.Id.ToString(), row.Type, protection.Restore(row))
                    {
                        PartitionKey = row.PartitionKey,
                        DeduplicationId = row.DeduplicationId,
                    };
                    await transport.PublishAsync(message, ct).ConfigureAwait(false);
                    await store.MarkPublishedAsync(row.Id, ct).ConfigureAwait(false);
                    heartbeat.Beat();
                }

                return batch.Count >= claim.BatchSize;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                Log.Failed(logger, exception.GetType().ToString());
                return false;
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.OutboxRelayStarted, EventName = nameof(TelemetryCatalog.OutboxRelayStarted), Level = LogLevel.Information,
            Message = "The outbox relay started; it polls every {PollInterval} and on a local signal")]
        public static partial void Started(ILogger logger, TimeSpan pollInterval);

        [LoggerMessage(EventId = TelemetryCatalog.OutboxRelayFailed, EventName = nameof(TelemetryCatalog.OutboxRelayFailed), Level = LogLevel.Error,
            Message = "A run of the outbox relay failed with {ExceptionType}; the next run claims again")]
        public static partial void Failed(ILogger logger, string exceptionType);
    }
}
