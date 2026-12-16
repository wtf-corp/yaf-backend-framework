namespace YAF.Infrastructure.Processes;

/// <summary>The port through which the process router reads and writes <c>yaf_process_state</c> (04 §9). The persistence package implements
/// it over the unit of work's context.</summary>
/// <remarks>
/// <para>Every call belongs to the caller's unit of work and throws outside one: the state commits or rolls back with the handler's changes,
/// its outbox writes and the inbox record of the message. A call reaches only the processes of the context's tenant.</para>
/// <para>Both reads lock the row until the unit of work ends, so the messages of one process are handled one after the other: a second
/// reader of the row waits, then reads what the first committed. Processes of other keys are not held up.</para>
/// </remarks>
public interface IProcessStateStore
{
    /// <summary>Reads a process and locks its row, for a message that does not start one.</summary>
    /// <param name="type">The consumer name of the process manager.</param>
    /// <param name="key">The correlation key as invariant text.</param>
    /// <param name="ct">Cancels the read and the wait for the lock.</param>
    /// <returns>The process, active or completed; <see langword="null"/> when there is none, and nothing is locked.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    ValueTask<StoredProcess?> LoadForUpdateAsync(string type, string key, CancellationToken ct);

    /// <summary>Reads a process and locks its row, creating it when there is none, for a message that starts one.</summary>
    /// <remarks>Of two start messages at once, the second waits for the first one's unit of work. When that commits, the second gets the
    /// process the first created; when it rolls back, the second creates the process itself. Neither fails on the other's row.</remarks>
    /// <param name="type">The consumer name of the process manager.</param>
    /// <param name="key">The correlation key as invariant text.</param>
    /// <param name="ct">Cancels the write and the wait for the lock.</param>
    /// <returns>The process, and whether this call created it. A created one is <see cref="StoredProcess.Active"/> with version 0 and the
    /// data <c>{}</c>; an existing one is as last saved, and may be completed.</returns>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope.</exception>
    ValueTask<(StoredProcess Process, bool Created)> CreateForUpdateAsync(string type, string key, CancellationToken ct);

    /// <summary>Saves the data and the status of a process and raises its stored version by one; written when the unit of work
    /// commits.</summary>
    /// <param name="process">The process as this unit of work loaded or created it, with its new data and status.</param>
    /// <exception cref="InvalidOperationException">No unit of work is active in the caller's scope, or it did not load or create the
    /// process and so does not hold its lock.</exception>
    void Save(StoredProcess process);
}
