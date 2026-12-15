namespace YAF.Infrastructure.Jobs;

/// <summary>Wakes the host's job runners before their next poll (07 §1.1, wake-up), so a committed job is claimed at once.</summary>
public interface IJobSignal
{
    /// <summary>Tells the runners that rows may be due; call after a transaction that added rows has committed. Never blocks or throws.</summary>
    void Notify();
}
