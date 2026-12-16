using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Processes;

/// <summary>
/// The statements on <c>yaf_process_state</c> that need SQL of the database provider (<c>04</c> §9): the process state store of
/// <see cref="YafProcessPersistenceExtensions.UseProcessState{TContext}"/> calls them on the unit-of-work context, in the unit of work's
/// transaction.
/// </summary>
/// <remarks>
/// Implemented by a provider package for a context that implements <see cref="IProcessDbContext"/>. Both statements run on the connection and
/// in the transaction open on the context. Neither flushes nor changes its change tracker: the store attaches the row it locked, and saves
/// it through the context.
/// </remarks>
public interface IProcessStateLocks
{
    /// <summary>
    /// Inserts the row at once, with one statement, unless the tenant has a row of the same process type and correlation key. It waits for
    /// another transaction that is inserting such a row: when that one commits, nothing is written; when it rolls back, the row is. A
    /// conflict raises no error, so the transaction stays usable.
    /// </summary>
    /// <param name="row">The row to insert, with every column set as it is to be stored.</param>
    /// <param name="ct">Cancels the statement and its wait.</param>
    /// <returns><see langword="true"/> when the row was written; <see langword="false"/> when the tenant has one.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    Task<bool> TryInsertAsync(ProcessStateRow row, CancellationToken ct);

    /// <summary>
    /// Reads a row and locks it until the transaction ends. It waits for another transaction that holds the lock, then reads what that one
    /// committed. Rows of other keys are not locked.
    /// </summary>
    /// <param name="tenant">The tenant whose row is read. No other tenant's row is, also inside a cross-tenant elevation.</param>
    /// <param name="type">The consumer name of the process manager.</param>
    /// <param name="key">The correlation key as invariant text. It may be personal data: never log it.</param>
    /// <param name="ct">Cancels the read and its wait.</param>
    /// <returns>The row as stored, not tracked by the context; <see langword="null"/> when there is none, and nothing is locked.</returns>
    Task<ProcessStateRow?> LockAsync(TenantId tenant, string type, string key, CancellationToken ct);
}
