using Npgsql;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Persistence.EfCore.PostgreSql.Messaging;

// Tells the other instances of the service that rows may be ready (06 §3.1, wake-up; 05 §10; plan 0028, T9, deviation 1). The unit of work
// calls it after a commit that wrote an outbox row. It wakes the local relay at once, then sends NOTIFY yaf_outbox in the background on a
// short-lived connection of its own data source over ConnectionStrings:<name>-direct, never on the listener's, which sits in a wait. Calls
// made while a notification is being sent mark one more to send, no more. It never blocks or throws: a notification that fails or is dropped
// costs the other instances at most one poll interval. Without the relay's local signal (a host without messaging) it only notifies.
internal sealed class OutboxNotifier(IOutboxSignal? local, string directConnectionString) : IOutboxSignal, IDisposable, IAsyncDisposable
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
        local?.Notify();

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
                var command = _dataSource.CreateCommand("NOTIFY yaf_outbox");
                await using (command.ConfigureAwait(false))
                {
                    await command.ExecuteNonQueryAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // The other instances find the rows at their next poll.
            }

            if (Interlocked.CompareExchange(ref _state, Idle, Sending) == Sending)
            {
                return;
            }

            Volatile.Write(ref _state, Sending);
        }
    }
}
