namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// A row of <c>yaf_security_events</c>: one security event with the fields of <c>09</c> §8. Mapped for a context that implements
/// <see cref="ISecurityEventsDbContext"/>.
/// </summary>
/// <remarks>
/// The table is append-only and partitioned by month of <see cref="OccurredAt"/>, so its key is <c>(id, occurred_at)</c>. It is shared
/// across tenants: an event may have no tenant, and the tenant of one that has is the column <c>tenant_id</c>, which no filter and no
/// row-level security read. The property is <see cref="Tenant"/>, not <c>TenantId</c>, so that the isolation checks do not take the table
/// for a tenant-owned one. Severity and outcome are stored by name.
/// </remarks>
[SharedAcrossTenants("A security event may have no tenant (09 §8), and the events of every tenant are read together for incident support.")]
public sealed class SecurityEventRow
{
    /// <summary>Gets or sets the event's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets when the event happened, in UTC (column <c>occurred_at</c>), the table's partition column.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Gets or sets the event type, such as <c>authz.denied</c> (column <c>type</c>, at most 100 characters).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Gets or sets how serious the event is, by name, such as <c>Warning</c> (column <c>severity</c>, at most 16 characters).</summary>
    public string Severity { get; set; } = string.Empty;

    /// <summary>Gets or sets the tenant the operation was for (column <c>tenant_id</c>); <see langword="null"/> when it had none.</summary>
    public Guid? Tenant { get; set; }

    /// <summary>
    /// Gets or sets the principal that acted, written <c>&lt;kind&gt;:&lt;id&gt;</c> (column <c>actor</c>, at most 200 characters);
    /// <see langword="null"/> when none was known.
    /// </summary>
    public string? Actor { get; set; }

    /// <summary>
    /// Gets or sets the user who started the operation, written as <see cref="Actor"/> (column <c>initiator</c>, at most 200 characters);
    /// <see langword="null"/> when the work had no initiator.
    /// </summary>
    public string? Initiator { get; set; }

    /// <summary>Gets or sets the entry point of the work, such as <c>http</c> or <c>job</c> (column <c>origin</c>, at most 50 characters).</summary>
    public string? Origin { get; set; }

    /// <summary>
    /// Gets or sets the client's address, truncated as <c>Privacy:IpTruncation</c> says (column <c>client_address</c>, at most 45 characters);
    /// <see langword="null"/> when there was no client.
    /// </summary>
    public string? ClientAddress { get; set; }

    /// <summary>Gets or sets the correlation id of the work (column <c>correlation_id</c>); <see langword="null"/> when there was none.</summary>
    public Guid? CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the W3C trace id of the work, 32 hexadecimal digits (column <c>trace_id</c>); <see langword="null"/> when there was no trace.
    /// </summary>
    public string? TraceId { get; set; }

    /// <summary>Gets or sets what became of the operation, by name, such as <c>Denied</c> (column <c>outcome</c>, at most 16 characters).</summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name of what the operation was aimed at, such as a request type, never a value (column <c>resource</c>, at most
    /// 500 characters).
    /// </summary>
    public string? Resource { get; set; }

    /// <summary>
    /// Gets or sets why the event happened, such as an error code or an elevation's reason, never a value (column <c>reason</c>, at most
    /// 1000 characters).
    /// </summary>
    public string? Reason { get; set; }

    /// <summary>
    /// Gets or sets the event's data as a JSON value, with its classified values redacted (column <c>data</c>, <c>jsonb</c>);
    /// <see langword="null"/> when the event has none.
    /// </summary>
    public string? Data { get; set; }
}
