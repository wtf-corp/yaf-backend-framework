namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>Wakes the host's outbox relay before its next poll (06 §3.1, wake-up), so a committed message is published at once.</summary>
public interface IOutboxSignal
{
    /// <summary>Tells the relay that rows may be ready; call after a unit of work that added rows has committed. Never blocks or throws.</summary>
    void Notify();
}
