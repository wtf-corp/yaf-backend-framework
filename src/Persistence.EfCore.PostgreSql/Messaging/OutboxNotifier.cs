using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.PostgreSql.Notifications;

namespace YAF.Persistence.EfCore.PostgreSql.Messaging;

// Tells the other instances of the service that rows may be ready (06 §3.1, wake-up; 05 §10; plan 0028, T9, deviation 1): the outbox's
// registration of the channel notifier (plan 0032, T45), on channel yaf_outbox. The unit of work calls it after a commit that wrote an outbox
// row. It wakes the local relay at once, then sends NOTIFY yaf_outbox in the background; calls made while a notification is being sent mark one
// more to send, no more, and it never blocks or throws. Without the relay's local signal (a host without messaging) it only notifies.
internal sealed class OutboxNotifier(IOutboxSignal? local, string directConnectionString) : IOutboxSignal, IDisposable, IAsyncDisposable
{
    private readonly ChannelNotifier _notifier = new(local is null ? null : local.Notify, "yaf_outbox", directConnectionString);

    // Completes when the notifications requested so far, by the calls of one thread, have been sent or have failed.
    internal Task Sent => _notifier.Sent;

    // Called by Notify between its two compare-exchanges; null outside the tests of Persistence.EfCore.PostgreSql.Tests.
    internal Action? BetweenCompareExchanges
    {
        get => _notifier.BetweenCompareExchanges;
        set => _notifier.BetweenCompareExchanges = value;
    }

    public void Notify() => _notifier.Notify();

    public void Dispose() => _notifier.Dispose();

    public ValueTask DisposeAsync() => _notifier.DisposeAsync();
}
