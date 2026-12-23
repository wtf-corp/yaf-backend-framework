using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// The statement on idempotency keys that needs SQL of the database provider (<c>04</c> §6): the store of
/// <see cref="YafIdempotencyPersistenceExtensions.AddYafIdempotency{TContext}"/> calls it on the unit-of-work context, in the command's
/// transaction, before it reads the key's row.
/// </summary>
/// <remarks>
/// Implemented by a provider package for a context that implements <see cref="IIdempotencyDbContext"/>. It runs on the connection and in the
/// transaction open on the context, and neither flushes nor changes the context's change tracker.
/// </remarks>
public interface IIdempotencyStatements
{
    /// <summary>
    /// Takes the lock of the tenant's key until the transaction ends, without waiting. Another transaction that holds it is a request with the
    /// key that is still running.
    /// </summary>
    /// <param name="tenant">The tenant of the key.</param>
    /// <param name="key">The key as the caller sent it.</param>
    /// <param name="ct">Cancels the statement.</param>
    /// <returns><see langword="true"/> when the lock is taken; <see langword="false"/> when another transaction holds it.</returns>
    Task<bool> TryLockAsync(TenantId tenant, string key, CancellationToken ct);
}
