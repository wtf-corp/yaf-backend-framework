using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using YAF.Application.Messaging;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.PostgreSql.Notifications;

namespace YAF.Persistence.EfCore.PostgreSql.Messaging;

// Wakes the host's outbox relay when another instance commits a row (06 §3.1, wake-up; 05 §10; plan 0028, T8, deviation 1): the outbox's
// registration of the channel listener (plan 0032, T45), on channel yaf_outbox, with heartbeat yaf.outbox-listener, the poll interval
// Outbox:PollInterval and log events OutboxWakeUpMode and OutboxListenerFailed. A notification wakes the relay through its local signal, never
// IOutboxSignal, so it sends no notification in turn. It does not run in a migrator host nor in a host without an outbox store, as the relay
// does not.
internal sealed partial class OutboxListener(IServiceProvider services, string connectionName, string? directConnectionString, bool migrator)
    : ChannelListener(services, "yaf.outbox-listener", connectionName, directConnectionString)
{
    protected override NpgsqlCommand Listen(NpgsqlConnection connection) => new("LISTEN yaf_outbox", connection);

    protected override bool Serves(IServiceProvider services) =>
        !migrator && services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IOutboxStore));

    protected override Action LocalSignal(IServiceProvider services) =>
        services.GetRequiredKeyedService<IOutboxSignal>(OutboxServiceKeys.LocalSignal).Notify;

    protected override TimeSpan PollInterval(IServiceProvider services) =>
        services.GetRequiredService<IOptions<OutboxOptions>>().Value.PollInterval;

    protected override void LogWakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState) =>
        Log.WakeUpMode(logger, wakeUpMode, directConnectionKey, directConnectionState);

    protected override void LogFailed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay) =>
        Log.Failed(logger, directConnectionKey, exceptionType, retryDelay);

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
