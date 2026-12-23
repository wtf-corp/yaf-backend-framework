using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// A row of <c>yaf_idempotency</c> (<c>05</c> §2, <c>04</c> §6): the success of an idempotent command under its key, kept until
/// <see cref="ExpiresAt"/>. Mapped for a context that implements <see cref="IIdempotencyDbContext"/>.
/// </summary>
/// <remarks>
/// The key of the table is the tenant and the key. The rows are tenant-owned, so the tenant filter, the tenant's stamping and row-level
/// security apply to them. A row whose <see cref="ExpiresAt"/> has passed counts as absent until the purge removes it.
/// </remarks>
public sealed class IdempotencyRow : ITenantOwnedMemento
{
    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the key as the caller sent it (column <c>key</c>, at most 128 characters).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the name of the request, the one telemetry uses (column <c>request_name</c>, at most 200 characters).</summary>
    public string RequestName { get; set; } = string.Empty;

    /// <summary>Gets or sets the SHA-256 of the actor's kind and id and the serialized request (column <c>payload_hash</c>).</summary>
    public ReadOnlyMemory<byte> PayloadHash { get; set; }

    /// <summary>
    /// Gets or sets the success value's JSON, or its ciphertext when <see cref="ProtectedKeyId"/> is set (column <c>result</c>);
    /// <see langword="null"/> for a <c>Result</c> without a value. It may hold classified values: never log it.
    /// </summary>
    public ReadOnlyMemory<byte>? Result { get; set; }

    /// <summary>Gets or sets the highest classification of the result type's members (column <c>classification</c>, at most 40 characters).</summary>
    public string Classification { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the id of the key that encrypted <see cref="Result"/> (column <c>protected_key_id</c>, at most 100 characters), or
    /// <see langword="null"/> when it is stored in clear.
    /// </summary>
    public string? ProtectedKeyId { get; set; }

    /// <summary>Gets or sets when the row was stored (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the row stops counting and may be purged (column <c>expires_at</c>).</summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
