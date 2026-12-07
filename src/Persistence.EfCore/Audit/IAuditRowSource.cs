namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Reads the audit rows the sealer may link next, in commit-safe order (<c>05</c> §7, Hash chain): only rows whose transaction ended before
/// every transaction still running, so that no row committed later can come before one already sealed.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore.PostgreSql</c> for a context that implements <see cref="IAuditDbContext"/>. It reads through the
/// scope's audit context, in the transaction the caller has begun on it, and takes a transaction-level lock there, so that two instances
/// never seal at once; the caller appends the seals in the same transaction and commits it. Writers of audit rows take no lock.
/// </remarks>
public interface IAuditRowSource
{
    /// <summary>Reads the next unsealed rows that are safe to seal, ordered by their transaction id, then by id.</summary>
    /// <param name="maxRows">The largest number of rows to return; at least 1.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The rows; empty when none is sealable yet or another instance holds the lock.</returns>
    /// <exception cref="InvalidOperationException">The audit context has no transaction.</exception>
    Task<IReadOnlyList<AuditRow>> NextBatchAsync(int maxRows, CancellationToken ct);
}
