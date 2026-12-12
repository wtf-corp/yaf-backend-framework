namespace YAF.Application.Messaging;

// The service keys the outbox's packages share (plan 0028, T8). YAF.Infrastructure registers the relay's local signal under LocalSignal, and the
// listener of YAF.Persistence.EfCore.PostgreSql resolves it there, so that a notification it receives wakes the local relay and never sends
// another. Both read the one constant through the grants of ADR-0041, so the key cannot drift apart.
internal static class OutboxServiceKeys
{
    internal const string LocalSignal = "yaf.outbox.local";
}
