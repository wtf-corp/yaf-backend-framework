using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// A row of <c>yaf_audit_seals</c>: the link of one audit row into its tenant's hash chain (<c>05</c> §7). Mapped for a context that implements
/// <see cref="IAuditDbContext"/>.
/// </summary>
/// <remarks>
/// The sealer appends the rows and never updates one. The table is partitioned by month of <see cref="OccurredAt"/>, the audited row's, so
/// a seal lies in the month of its audit row whenever it was sealed and a month of both tables is dropped together; its key is
/// <c>(audit_id, occurred_at)</c>. The rows are tenant-owned, so the tenant filter and row-level security apply to them.
/// </remarks>
public sealed class AuditSealRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the id of the sealed audit row (column <c>audit_id</c>).</summary>
    public Guid AuditId { get; set; }

    /// <summary>Gets or sets when the sealed audit row's change was saved, copied from it (column <c>occurred_at</c>).</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the position of the row in its tenant's chain, from 1 (column <c>sequence</c>).</summary>
    public long Sequence { get; set; }

    /// <summary>
    /// Gets or sets the hash of the previous link of the chain, as 64 lower-case hexadecimal digits (column <c>prev_hash</c>).
    /// </summary>
    public string PrevHash { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets <c>SHA-256(prev_hash ‖ canonical JSON of the audit row)</c>, as 64 lower-case hexadecimal digits (column <c>hash</c>).
    /// </summary>
    public string Hash { get; set; } = string.Empty;
}
