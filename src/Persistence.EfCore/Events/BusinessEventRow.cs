using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// A row of <c>yaf_business_events</c>: one business event, such as <c>registration.confirmed</c>, with its context (<c>05</c> §8). Mapped
/// for a context that implements <see cref="IBusinessEventsDbContext"/>.
/// </summary>
/// <remarks>
/// The table is append-only and partitioned by month of <see cref="OccurredAt"/>, so its key is <c>(id, occurred_at)</c>. The rows are
/// tenant-owned, so the tenant filter and row-level security apply to them.
/// </remarks>
public sealed class BusinessEventRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the row's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets when the event happened (column <c>occurred_at</c>), the table's partition column.</summary>
    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Gets or sets the event's dotted code, such as <c>registration.confirmed</c> (column <c>code</c>, at most 100 characters).</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets the id of what the event is about (column <c>subject_id</c>); <see langword="null"/> when it names none.</summary>
    public Guid? SubjectId { get; set; }

    /// <summary>
    /// Gets or sets the event's data bag as a JSON object (column <c>data</c>, <c>jsonb</c>), with its classified values redacted.
    /// </summary>
    public string Data { get; set; } = "{}";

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
}
