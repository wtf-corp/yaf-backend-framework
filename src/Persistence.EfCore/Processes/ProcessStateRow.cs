using YAF.Domain.Mementos;
using YAF.Infrastructure.Processes;

namespace YAF.Persistence.EfCore.Processes;

/// <summary>
/// A row of <c>yaf_process_state</c> (<c>04</c> §9): the state of one process of a process manager. Mapped for a context that implements
/// <see cref="IProcessDbContext"/>.
/// </summary>
/// <remarks>
/// A tenant has at most one row of a process type and correlation key, completed or not: a unique index covers the three columns. The rows
/// are tenant-owned, so the tenant filter and row-level security apply to them.
/// </remarks>
public sealed class ProcessStateRow : ITenantOwnedMemento
{
    /// <summary>Gets or sets the row's id (UUIDv7, column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <inheritdoc/>
    public Guid TenantId { get; set; }

    /// <summary>Gets or sets the consumer name of the process manager (column <c>process_type</c>, at most 200 characters).</summary>
    public string ProcessType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the correlation key as invariant text (column <c>correlation_key</c>, at most 200 characters). The row does not check the
    /// length: the database refuses a longer key.
    /// </summary>
    public string CorrelationKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the process's state as JSON (column <c>data</c>, <c>jsonb</c>, at most 1 MiB). It may hold classified values: never log it.
    /// </summary>
    public string Data { get; set; } = "{}";

    /// <summary>
    /// Gets or sets the state of the process, <see cref="StoredProcess.Active"/> or <see cref="StoredProcess.Completed"/> (column
    /// <c>status</c>, 16 characters).
    /// </summary>
    public string Status { get; set; } = StoredProcess.Active;

    /// <summary>Gets or sets how many times the process was saved (column <c>version</c>); 0 for one just created.</summary>
    public int Version { get; set; }

    /// <summary>Gets or sets when the process was created (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the process was last saved, or created when it never was (column <c>updated_at</c>).</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
