using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// A row of <c>yaf_audit_anchor</c>: a verified head of one tenant's chain, as the default <see cref="IAuditAnchor"/> records it (<c>05</c>
/// §7). Mapped for a context that implements <see cref="IAuditDbContext"/>.
/// </summary>
/// <remarks>
/// The table is append-only. It is only as far out of reach as the database: an anchor that writes elsewhere replaces it. The rows are
/// tenant-owned, so the tenant filter and row-level security apply to them.
/// </remarks>
public sealed class AuditAnchorRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the row's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the sequence of the verified head (column <c>sequence</c>).</summary>
    public long Sequence { get; set; }

    /// <summary>Gets or sets the hash of the verified head, as 64 lower-case hexadecimal digits (column <c>hash</c>).</summary>
    public string Hash { get; set; } = string.Empty;

    /// <summary>Gets or sets when the head was anchored (column <c>anchored_at</c>).</summary>
    public DateTimeOffset AnchoredAt { get; set; }
}
