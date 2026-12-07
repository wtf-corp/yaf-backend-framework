using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// A row of <c>yaf_subject_keys</c>: the data key of one data subject in one tenant, wrapped by the key ring (<c>05</c> §6, Per-subject
/// keys). Mapped for a context that implements <see cref="ISubjectKeysDbContext"/>.
/// </summary>
/// <remarks>
/// Field protection creates, reads and destroys the rows; a service does not. A tenant has at most one row of a subject that is not
/// destroyed: a unique index on <c>tenant_id</c> and <c>subject_id</c> covers the rows whose <c>destroyed_at</c> is not set. The rows are
/// tenant-owned, so the tenant filter and row-level security apply to them.
/// </remarks>
public sealed class SubjectKeyRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the key's id (UUIDv7, column <c>id</c>), which a value encrypted with the key names in its key id.</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the value of the data subject's id (column <c>subject_id</c>).</summary>
    public Guid SubjectId { get; set; }

    /// <summary>
    /// Gets or sets the data key wrapped by the key ring's <c>encryption</c> purpose, in the <c>yaf1</c> format (column <c>wrapped_key</c>,
    /// at most 200 characters); empty once the key is destroyed.
    /// </summary>
    public string WrappedKey { get; set; } = string.Empty;

    /// <summary>Gets or sets when the key was created (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the key was destroyed (column <c>destroyed_at</c>); <see langword="null"/> while it exists.</summary>
    public DateTimeOffset? DestroyedAt { get; set; }
}
