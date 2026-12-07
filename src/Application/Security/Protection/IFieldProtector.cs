namespace YAF.Application.Security.Protection;

/// <summary>
/// Encrypts and decrypts the protected fields of data objects at rest (<c>04</c> §10, <c>05</c> §6; ADR-0011). The repository base calls it
/// after the snapshot of an add or an update and after a load, on the whole graph in one batch; the read-model helpers call it on the rows a
/// query returned. Applications do not call it.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore</c>. A value is bound to its field id, its row id and its tenant: one copied to another row,
/// field or tenant does not decrypt. Neither method puts stored text in place of a value it cannot decrypt.
/// </remarks>
public interface IFieldProtector
{
    /// <summary>
    /// Sets the stored text of each field, and the lookup hash of a searchable one, from its clear bytes. A field whose clear bytes equal its
    /// entry in <see cref="ProtectedRow.Originals"/> keeps its stored text and hash.
    /// </summary>
    /// <param name="rows">The data objects to protect.</param>
    /// <param name="ct">Cancels the subject key lookup.</param>
    /// <returns>A task that completes when every field of every row is protected.</returns>
    Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct);

    /// <summary>
    /// Sets the clear bytes of each field from its stored text. A value whose subject key was destroyed yields <see langword="null"/> and
    /// marks the object with <see cref="IProtectedData.MarkErased"/>; a value stored before the field was protected is read as stored.
    /// </summary>
    /// <param name="rows">The data objects to unprotect.</param>
    /// <param name="ct">Cancels the subject key lookup.</param>
    /// <returns>A task that completes when every field of every row is unprotected.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">A value's key is not in the ring (security event
    /// <c>crypto.key_missing</c>), or the value or its associated data was altered (<c>crypto.decrypt_failed</c>).</exception>
    Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct);
}
