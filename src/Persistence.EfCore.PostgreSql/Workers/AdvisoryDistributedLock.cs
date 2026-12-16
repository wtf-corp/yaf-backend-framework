using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using YAF.Infrastructure.Workers;

namespace YAF.Persistence.EfCore.PostgreSql.Workers;

// A session advisory lock of PostgreSQL as the distributed lock (07 §4; 05 §10; ADR-0047; plan 0032, T54), on ConnectionStrings:<name>-direct
// only, since a transaction-mode pooler gives a statement no session of its own. Every attempt opens a session of its own, so a second attempt
// in one process is refused as one of another instance is; the handle keeps the session open, and PostgreSQL frees the lock when it ends. The
// connection is never pooled, so closing it ends the session, and it never joins an ambient transaction, which would keep it open.
internal sealed class AdvisoryDistributedLock(string connectionString, string connectionKey) : IDistributedLock
{
    // The handle waits on the connection, and Npgsql then sends a keepalive after this many idle seconds and fails the wait when no answer comes
    // within as many (NpgsqlConnector.Wait, 11.0.0). So a peer that vanished without closing the connection is noticed too.
    private const int KeepAliveSeconds = 10;

    // Also bounds the unlocking on a connection that broke unnoticed.
    private const int CommandTimeoutSeconds = 10;

    private readonly string _connectionString = new NpgsqlConnectionStringBuilder(connectionString)
    {
        Pooling = false,
        Enlist = false,
        KeepAlive = KeepAliveSeconds,
        CommandTimeout = CommandTimeoutSeconds,
    }.ConnectionString;

    // The configuration key of the connection string, for the log of the mode.
    public string ConnectionKey { get; } = connectionKey;

    public async ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var handle = new Handle(_connectionString, LockKey(name));
        try
        {
            if (await handle.TryTakeAsync(ct).ConfigureAwait(false))
            {
                return handle;
            }
        }
        catch
        {
            await handle.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await handle.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    // The same in every process and version of a service. The prefix keeps it apart from the migrator's and the audit sealer's keys; advisory
    // locks are local to the database already.
    private static long LockKey(string name)
        => BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"yaf.singleton/{name}")));

    // One attempt and, when it took the lock, its holder, which waits on the connection until it is disposed or the connection fails.
    private sealed class Handle : IDistributedLockHandle
    {
        private readonly NpgsqlConnection _connection;
        private readonly long _key;
        private readonly CancellationTokenSource _lost = new();
        private readonly CancellationTokenSource _released = new();
        private Task? _watching;
        private int _disposed;

        public Handle(string connectionString, long key)
        {
            _connection = new NpgsqlConnection(connectionString);
            _key = key;
            Lost = _lost.Token;
        }

        public CancellationToken Lost { get; }

        public async Task<bool> TryTakeAsync(CancellationToken ct)
        {
            await _connection.OpenAsync(ct).ConfigureAwait(false);
            var command = new NpgsqlCommand("SELECT pg_try_advisory_lock($1)", _connection) { Parameters = { new() { Value = _key } } };
            await using (command.ConfigureAwait(false))
            {
                if (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not true)
                {
                    return false;
                }
            }

            _watching = WatchAsync(_released.Token);
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await _released.CancelAsync().ConfigureAwait(false);
            await using (_connection.ConfigureAwait(false))
            {
                if (_watching is not null)
                {
                    await _watching.ConfigureAwait(false);
                    await UnlockAsync().ConfigureAwait(false);
                }
            }

            _released.Dispose();
            _lost.Dispose();
        }

        private async Task WatchAsync(CancellationToken released)
        {
            try
            {
                while (true)
                {
                    await _connection.WaitAsync(released).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Cancelling the wait leaves the connection usable; anything else broke it, and the lock with it.
                if (!released.IsCancellationRequested)
                {
                    await _lost.CancelAsync().ConfigureAwait(false);
                }
            }
        }

        // Closing the connection frees the lock too, but the server does so only after the close has returned.
        private async Task UnlockAsync()
        {
            if (_lost.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var command = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", _connection) { Parameters = { new() { Value = _key } } };
                await using (command.ConfigureAwait(false))
                {
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The connection broke meanwhile: the end of its session frees the lock.
            }
        }
    }
}
