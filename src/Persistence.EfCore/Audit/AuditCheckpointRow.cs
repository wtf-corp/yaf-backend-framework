using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// A row of <c>yaf_audit_checkpoints</c>: the signed head of one tenant's chain at the end of a month, written before the month is dropped
/// (<c>05</c> §7, Retention by partition). Verification starts from the latest checkpoint. Mapped for a context that implements
/// <see cref="IAuditDbContext"/>.
/// </summary>
/// <remarks>The rows are tenant-owned, so the tenant filter and row-level security apply to them.</remarks>
public sealed class AuditCheckpointRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the checkpoint's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the month the checkpoint closes, as its first day (column <c>month</c>).</summary>
    public DateOnly Month { get; set; }

    /// <summary>Gets or sets the sequence of the last sealed row of the tenant in that month (column <c>last_sequence</c>).</summary>
    public long LastSequence { get; set; }

    /// <summary>Gets or sets the hash of that row's seal, as 64 lower-case hexadecimal digits (column <c>last_hash</c>).</summary>
    public string LastHash { get; set; } = string.Empty;

    /// <summary>Gets or sets how many rows of the tenant the month holds (column <c>row_count</c>).</summary>
    public long RowCount { get; set; }

    /// <summary>Gets or sets the id of the key of the <c>audit</c> ring that signed the checkpoint (column <c>key_id</c>, at most 32 characters).</summary>
    public string KeyId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the HMAC-SHA-256 of the checkpoint's canonical form under that key, as 64 lower-case hexadecimal digits (column
    /// <c>signature</c>).
    /// </summary>
    public string Signature { get; set; } = string.Empty;

    /// <summary>Gets or sets when the checkpoint was written (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
