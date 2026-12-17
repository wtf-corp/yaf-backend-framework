using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Infrastructure.Health;

namespace YAF.Persistence.EfCore.PostgreSql.Notifications;

// Wakes a local signal of the host when another instance sends NOTIFY on a channel (06 §3.1 and 07 §1.1, wake-up; ADR-0046; plan 0032, T45).
// It listens on ConnectionStrings:<name>-direct only, since LISTEN needs a session of its own, which a transaction-mode pooler on the main
// connection does not give and which no connection string reveals. It logs once at start which mode is active; without the direct connection
// the work polls alone and the listener ends there. A notification wakes the local signal, never the channel's notifier, so it sends no
// notification in turn. It beats its heartbeat after each wait of the poll interval (07 §4). A lost connection is logged with the exception's
// type only, and it listens again after a poll interval on the host's clock, while the work polls. Each listener has a connection of its own,
// so two channels share no state. A subclass is one channel's registration: it names whether the host has the work the channel wakes, the
// LISTEN command of its channel, the local signal, the poll interval and the log methods. The command's text is a literal of the subclass, as
// the channel's name cannot be a parameter of LISTEN and a query is never built from a value (CA2100).
internal abstract class ChannelListener : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly string _heartbeatName;
    private readonly string _directConnectionKey;
    private readonly string? _directConnectionString;

    protected ChannelListener(
        IServiceProvider services, string heartbeatName, string connectionName, string? directConnectionString)
    {
        _services = services;
        _heartbeatName = heartbeatName;
        _directConnectionKey = $"ConnectionStrings:{connectionName}-direct";
        _directConnectionString = directConnectionString;
    }

    // Whether the host has the work the channel wakes; without it the listener logs nothing and ends.
    protected abstract bool Serves(IServiceProvider services);

    // The command LISTEN <channel> on the connection.
    protected abstract NpgsqlCommand Listen(NpgsqlConnection connection);

    // Wakes the work of this host only; resolved once at start, when the listener serves and the direct connection is set, before the
    // listener opens its first connection.
    protected abstract Action LocalSignal(IServiceProvider services);

    protected abstract TimeSpan PollInterval(IServiceProvider services);

    protected abstract void LogWakeUpMode(ILogger logger, string wakeUpMode, string directConnectionKey, string directConnectionState);

    protected abstract void LogFailed(ILogger logger, string directConnectionKey, string exceptionType, TimeSpan retryDelay);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Serves(_services))
        {
            return;
        }

        var logger = _services.GetRequiredService<ILoggerFactory>().CreateLogger(GetType());
        if (_directConnectionString is not { Length: > 0 } directConnectionString)
        {
            LogWakeUpMode(logger, "polling", _directConnectionKey, "not set");
            return;
        }

        LogWakeUpMode(logger, "notifications", _directConnectionKey, "set");
        var signal = LocalSignal(_services);
        var pollInterval = PollInterval(_services);
        var time = _services.GetRequiredService<TimeProvider>();
        var heartbeat = _services.GetRequiredService<IHeartbeatRegistry>().Register(_heartbeatName, pollInterval);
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
                    LogFailed(logger, _directConnectionKey, exception.GetType().ToString(), pollInterval);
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

    private async Task ListenAsync(string connectionString, Action signal, Heartbeat heartbeat, TimeSpan pollInterval, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            connection.Notification += (_, _) => signal();
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var listen = Listen(connection);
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
}
