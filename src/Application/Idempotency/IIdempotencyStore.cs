using YAF.Core.Ids;

namespace YAF.Application.Idempotency;

/// <summary>
/// The store of the keys of idempotent commands (<see cref="Pipeline.IdempotentAttribute"/>), one row per tenant and key in
/// <c>yaf_idempotency</c> (<c>04</c> §6). The persistence package implements it; the pipeline calls it.
/// </summary>
/// <remarks>
/// Both methods run inside the unit of work, in the command's transaction: the claim's lock is released and the stored row committed or
/// rolled back with the change, so a key is recorded exactly when its effects are.
/// </remarks>
public interface IIdempotencyStore
{
    /// <summary>
    /// Claims <paramref name="key"/> for the current transaction: takes the key's lock, then reads its row. A row whose expiry has passed
    /// counts as absent.
    /// </summary>
    /// <param name="tenant">The tenant of the context; keys are per tenant.</param>
    /// <param name="key">The key as the caller sent it.</param>
    /// <param name="requestName">The name of the request, the one telemetry uses.</param>
    /// <param name="payloadHash">The SHA-256 of the actor's kind and id and the serialized request.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// <see cref="IdempotencyClaim.InProgress"/> when another transaction holds the lock; otherwise <see cref="IdempotencyClaim.None"/>
    /// without a row, a <see cref="IdempotencyClaim.Replay"/> of the stored result for a row with the same request name and hash, and
    /// <see cref="IdempotencyClaim.Reused"/> for any other row.
    /// </returns>
    ValueTask<IdempotencyClaim> ClaimAsync(TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, CancellationToken ct);

    /// <summary>
    /// Writes the row of a claimed key with the handler's success, in the current transaction, replacing an expired row. The store sets the
    /// expiry from its retention; the row commits with the command's change, or not at all.
    /// </summary>
    /// <param name="tenant">The tenant the key was claimed for.</param>
    /// <param name="key">The claimed key.</param>
    /// <param name="requestName">The name of the request, as claimed.</param>
    /// <param name="payloadHash">The payload hash, as claimed.</param>
    /// <param name="result">The success to return to a later request with the key.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the row is added to the transaction.</returns>
    ValueTask StoreAsync(
        TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, StoredIdempotencyResult result, CancellationToken ct);
}
