using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// A row of <c>yaf_audit</c>: one insert, update or delete of an audited entity, written in the transaction of the change (<c>05</c> §7).
/// Mapped for a context that implements <see cref="IAuditDbContext"/>.
/// </summary>
/// <remarks>
/// The table is append-only and partitioned by month of <see cref="OccurredAt"/>, so its key is <c>(id, occurred_at)</c>. A row has no chain
/// fields: the sealer links it into its tenant's chain later, in <c>yaf_audit_seals</c>. The rows are tenant-owned, so the tenant filter and
/// row-level security apply to them.
/// </remarks>
public sealed class AuditRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the row's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets when the change was saved (column <c>occurred_at</c>), the table's partition column.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Gets or sets the principal that acted, written <c>&lt;kind&gt;:&lt;id&gt;</c> (column <c>actor</c>, at most 200 characters).</summary>
    public string Actor { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the user who started the operation, written as <see cref="Actor"/> (column <c>initiator</c>, at most 200 characters);
    /// <see langword="null"/> when the work had no initiator.
    /// </summary>
    public string? Initiator { get; set; }

    /// <summary>Gets or sets the entry point of the work, such as <c>http</c> or <c>job</c> (column <c>origin</c>, at most 50 characters).</summary>
    public string Origin { get; set; } = string.Empty;

    /// <summary>Gets or sets the correlation id of the work (column <c>correlation_id</c>).</summary>
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the W3C trace id of the work, 32 hexadecimal digits (column <c>trace_id</c>); <see langword="null"/> when there was no trace.
    /// </summary>
    public string? TraceId { get; set; }

    /// <summary>Gets or sets the memento type of the changed entity, written as in field ids (column <c>entity</c>, at most 200 characters).</summary>
    public string Entity { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of the changed entity (column <c>entity_id</c>).</summary>
    public Guid EntityId { get; set; }

    /// <summary>Gets or sets what was done: <c>insert</c>, <c>update</c> or <c>delete</c> (column <c>operation</c>, at most 16 characters).</summary>
    public string Operation { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the changed members as a JSON object, member → <c>{old, new}</c> (column <c>changes</c>, <c>jsonb</c>). Values follow the
    /// members' classification: a secret member is listed by name only, a protected member by its ciphertext.
    /// </summary>
    public string Changes { get; set; } = "{}";

    /// <summary>
    /// Gets or sets the id of the transaction that wrote the row (column <c>xact_id</c>, <c>bigint</c>), filled by the database. The sealer
    /// seals rows in the order of this id, so that a row committed late never lands before one already sealed.
    /// </summary>
    public long XactId { get; set; }
}
