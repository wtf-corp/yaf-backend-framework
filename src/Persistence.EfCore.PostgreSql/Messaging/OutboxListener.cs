using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using YAF.Application.Messaging;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Persistence.EfCore.PostgreSql.Messaging;

// Wakes the host's outbox relay when another instance commits a row (06 §3.1, wake-up; 05 §10; plan 0028, T8, deviation 1). It listens for
// NOTIFY yaf_outbox on ConnectionStrings:<name>-direct only, since LISTEN needs a session of its own, which a transaction-mode pooler on the main
// connection does not give and which no connection string reveals. It logs once at start which mode is active; without the direct connection
// the relay polls alone and the listener ends there. A notification wakes the relay through its local signal, never IOutboxSignal, so it sends
// no notification in turn. It beats yaf.outbox-listener after each wait of Outbox:PollInterval (07 §4). A lost connection is logged with the
// exception's type only, and it listens again after a poll interval on the host's clock, while the relay polls. It does not run in a migrator
// host nor in a host without an outbox store, as the relay does not.
internal sealed partial class OutboxListener(IServiceProvider services, string connectionName, string? directConnectionString, bool migrator)
    : BackgroundService
{
    private const string HeartbeatName = "yaf.outbox-listener";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator || !services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IOutboxStore)))
        {
            return;
        }

        var logger = services.GetRequiredService<ILogger<OutboxListener>>();
        var key = $"ConnectionStrings:{connectionName}-direct";
        if (directConnectionString is not { Length: > 0 })
        {
            Log.WakeUpMode(logger, "polling", key, "not set");
            return;
        }

        Log.WakeUpMode(logger, "notifications", key, "set");
        var signal = services.GetRequiredKeyedService<IOutboxSignal>(OutboxServiceKeys.LocalSignal);
        var pollInterval = services.GetRequiredService<IOptions<OutboxOptions>>().Value.PollInterval;
        var time = services.GetRequiredService<TimeProvider>();
        var heartbeat = services.GetRequiredService<IHeartbeatRegistry>().Register(HeartbeatName, pollInterval);
        try
        {
            while (true)
            {
                try
                {
                    await ListenAsync(directConnectionString, signal, heartbeat, pollInterval, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && !stoppingToken.IsCancellationRequested)
                {
                    Log.Failed(logger, key, exception.GetType().ToString(), pollInterval);
                    heartbeat.Beat();
                    await Task.Delay(pollInterval, time, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops, which cancels the wait; what the connection throws then is not a failure.
        }
    }

    private static async Task ListenAsync(
        string connectionString, IOutboxSignal signal, Heartbeat heartbeat, TimeSpan pollInterval, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            connection.Notification += (_, _) => signal.Notify();
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var listen = new NpgsqlCommand("LISTEN yaf_outbox", connection);
            await using (listen.ConfigureAwait(false))
            {
                await listen.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            while (true)
            {
                heartbeat.Beat();
                await connection.WaitAsync(pollInterval, ct).ConfigureAwait(false);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.OutboxWakeUpMode, EventName = nameof(TelemetryCatalog.OutboxWakeUpMode), Level = LogLevel.Information,
            Message = "The outbox relay is woken by {WakeUpMode}: {DirectConnectionKey} is {DirectConnectionState}")]
        public static partial void WakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState);

        [LoggerMessage(EventId = TelemetryCatalog.OutboxListenerFailed, EventName = nameof(TelemetryCatalog.OutboxListenerFailed), Level = LogLevel.Warning,
            Message = "The outbox listener on {DirectConnectionKey} failed with {ExceptionType}; it listens again after {RetryDelay}, and the relay polls meanwhile")]
        public static partial void Failed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay);
    }
}
