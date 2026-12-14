using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using YAF.Application.Telemetry;

namespace YAF.Messaging.RabbitMq;

// The host's one connection to the broker (06 §6.1; plan 0028, T13), opened on first use from the broker's AMQP URI, with the client's
// automatic recovery of the connection and its topology. A connection lost other than by this host logs 6001 with the reason's type, its
// recovery 6002; neither logs the URI or the broker's reply text. Checked against RabbitMQ.Client 7.3.0 (its XML docs and research §2).
internal sealed partial class RabbitMqConnection(string connectionString, ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _disposing = new();
    private IConnection? _connection;
    private volatile bool _blocked;
    private int _disposed;

    // The adapter's logger, which its subscriptions log through too (plan 0030, T10).
    public ILogger Logger => logger;

    // Whether the connection is open and the broker does not block it; false before the first use.
    public bool IsOpen => Volatile.Read(ref _connection) is { IsOpen: true } && !_blocked;

    // A test's hook, awaited with each connection this opens, before the disposal is checked; null outside tests (plan 0031, T4).
    internal Func<IConnection, Task>? Opened { get; init; }

    // Opens the connection on the first call; a failed attempt throws, and the next call tries again. Once the disposal has begun it throws
    // ObjectDisposedException, and a connection it was opening meanwhile is closed.
    public async ValueTask<IConnection> GetAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref _connection) is { } open)
        {
            return open;
        }

        await WaitForGateAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            if (_connection is { } existing)
            {
                return existing;
            }

            var factory = new ConnectionFactory { Uri = new Uri(connectionString), AutomaticRecoveryEnabled = true, TopologyRecoveryEnabled = true };
            var connection = await factory.CreateConnectionAsync(ct).ConfigureAwait(false);
            if (Opened is { } opened)
            {
                await opened(connection).ConfigureAwait(false);
            }

            if (Volatile.Read(ref _disposed) == 1)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(RabbitMqConnection));
            }

            connection.ConnectionShutdownAsync += OnShutdownAsync;
            connection.RecoverySucceededAsync += OnRecoveredAsync;
            connection.ConnectionBlockedAsync += OnBlockedAsync;
            connection.ConnectionUnblockedAsync += OnUnblockedAsync;
            Volatile.Write(ref _connection, connection);
            return connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    // Waits for a first use in progress, then closes the connection; a second call does nothing. Every caller queued behind it then throws.
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _disposing.CancelAsync().ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Interlocked.Exchange(ref _connection, null) is { } connection)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
            _disposing.Dispose();
        }
    }

    // The disposal cancels the wait of every caller queued for the gate before it disposes the gate, which would drop them without waking
    // them (plan 0031, research §1); a caller whose wait the disposal cancelled throws ObjectDisposedException, as does one that comes after
    // the disposal, from the disposed token source or gate.
    private async Task WaitForGateAsync(CancellationToken ct)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, _disposing.Token);
        try
        {
            await _gate.WaitAsync(waiting.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ObjectDisposedException(nameof(RabbitMqConnection));
        }
    }

    private Task OnShutdownAsync(object sender, ShutdownEventArgs args)
    {
        if (args.Initiator != ShutdownInitiator.Application)
        {
            Log.ConnectionLost(logger, args.Initiator, args.ReplyCode, args.Exception?.GetType().FullName ?? "none");
        }

        return Task.CompletedTask;
    }

    // The recovered connection is a new one, which may never get the unblock sent to the one the broker blocked (plan 0030, research §3).
    internal Task OnRecoveredAsync(object sender, AsyncEventArgs args)
    {
        _blocked = false;
        Log.ConnectionRecovered(logger);
        return Task.CompletedTask;
    }

    internal Task OnBlockedAsync(object sender, ConnectionBlockedEventArgs args) => SetBlocked(true);

    private Task OnUnblockedAsync(object sender, AsyncEventArgs args) => SetBlocked(false);

    private Task SetBlocked(bool blocked)
    {
        _blocked = blocked;
        return Task.CompletedTask;
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.BrokerConnectionLost, EventName = nameof(TelemetryCatalog.BrokerConnectionLost), Level = LogLevel.Warning,
            Message = "The connection to the RabbitMQ broker was lost, initiated by {Initiator} with reply code {ReplyCode} and reason {ReasonType}; it is being recovered")]
        public static partial void ConnectionLost(ILogger logger, ShutdownInitiator initiator, ushort replyCode, string reasonType);

        [LoggerMessage(EventId = TelemetryCatalog.BrokerConnectionRecovered, EventName = nameof(TelemetryCatalog.BrokerConnectionRecovered),
            Level = LogLevel.Information, Message = "The connection to the RabbitMQ broker recovered")]
        public static partial void ConnectionRecovered(ILogger logger);
    }
}
