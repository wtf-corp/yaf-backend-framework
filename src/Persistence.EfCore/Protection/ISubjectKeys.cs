using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Destroys the data key of a data subject: the crypto-shredding step of erasure (<c>05</c> §6, <c>11</c> §5 step 3). Every value encrypted
/// with the key becomes permanently unintelligible, also in the audit trail, in soft-deleted rows and in backups.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore</c> for a context that implements <see cref="ISubjectKeysDbContext"/>. A value whose subject key
/// is destroyed is read as the member's default, and the aggregate restored from its row reports <c>IsErased</c>. Destroying a key cannot be
/// undone: run the erasure's earlier steps first.
/// </remarks>
public interface ISubjectKeys
{
    /// <summary>
    /// Destroys the data key of <paramref name="subject"/> in the execution context's tenant: sets its <c>destroyed_at</c>, overwrites the
    /// wrapped key with an empty value, drops the key from this instance's cache and records the security event
    /// <c>crypto.subject_key_destroyed</c>. Other instances stop using the key when their cache entry expires
    /// (<c>Encryption:SubjectKeyCacheSeconds</c>).
    /// </summary>
    /// <param name="subject">The data subject whose key to destroy.</param>
    /// <param name="ct">Cancels the update.</param>
    /// <returns>A task that completes when the key is destroyed.</returns>
    Task DestroyAsync(DataSubjectId subject, CancellationToken ct);
}
