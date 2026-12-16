using Npgsql;

namespace YAF.Persistence.EfCore.PostgreSql.Notifications;

// Tells the other instances of the service that work may be ready on a channel (06 §3.1 and 07 §1.1, wake-up; ADR-0046; plan 0032, T45). It
// wakes the local work at once, then sends a notification on its channel in the background, with pg_notify and the empty payload NOTIFY
// sends, on a short-lived connection of its own data source over ConnectionStrings:<name>-direct, never on a listener's, which sits in a wait.
// Calls made while a notification is being sent mark one more to send, no more. It never blocks or throws: a notification that fails or is
// dropped costs the other instances at most one poll interval. Without a local signal it only notifies. Each channel's registration holds one
// of its own.
internal sealed class ChannelNotifier(Action? local, string channel, string directConnectionString) : IDisposable, IAsyncDisposable
{
    private const int Idle = 0;
    private const int Sending = 1;
    private const int SendAgain = 2;

    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(directConnectionString);
    private int _state;
    private Task _sent = Task.CompletedTask;

    // Completes when the notifications requested so far, by the calls of one thread, have been sent or have failed.
    internal Task Sent => Volatile.Read(ref _sent);

    // Called by Notify between its two compare-exchanges; null outside the tests of Persistence.EfCore.PostgreSql.Tests, which hold the call
    // there until the sending loop has ended.
    internal Action? BetweenCompareExchanges { get; set; }

    public void Notify()
    {
        local?.Invoke();

        // A loop that ends between the two compare-exchanges leaves Idle, and this call then starts the next one (item 39).
        while (true)
        {
            if (Interlocked.CompareExchange(ref _state, Sending, Idle) == Idle)
            {
                Volatile.Write(ref _sent, Task.Run(SendAsync));
                return;
            }

            BetweenCompareExchanges?.Invoke();
            if (Interlocked.CompareExchange(ref _state, SendAgain, Sending) != Idle)
            {
                return;
            }
        }
    }

    // For a provider disposed synchronously (item 40); waits for the notifications requested so far, as DisposeAsync does.
    public void Dispose()
    {
        Sent.GetAwaiter().GetResult();
        _dataSource.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await Sent.ConfigureAwait(false);
        await _dataSource.DisposeAsync().ConfigureAwait(false);
    }

    // Sends until no call asked for another; only this loop leaves SendAgain, so it may write Sending there.
    private async Task SendAsync()
    {
        while (true)
        {
            try
            {
                var command = _dataSource.CreateCommand("SELECT pg_notify($1, '')");
                command.Parameters.Add(new NpgsqlParameter { Value = channel });
                await using (command.ConfigureAwait(false))
                {
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The other instances find the work at their next poll.
            }

            if (Interlocked.CompareExchange(ref _state, Idle, Sending) == Sending)
            {
                return;
            }

            Volatile.Write(ref _state, Sending);
        }
    }
}
