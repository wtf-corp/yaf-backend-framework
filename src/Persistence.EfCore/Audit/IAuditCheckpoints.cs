namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Writes the signed checkpoints of a month of the audit trail (<c>05</c> §7, Retention by partition): before a month is dropped, the head of
/// each tenant's chain in it, signed with HMAC-SHA-256 under the key ring of purpose <c>audit</c>, becomes the start of verification.
/// </summary>
/// <remarks>Implemented by <c>YAF.Persistence.EfCore</c> for a context that implements <see cref="IAuditDbContext"/>.</remarks>
public interface IAuditCheckpoints
{
    /// <summary>
    /// Seals the month's remaining sealable rows, then writes one checkpoint to <c>yaf_audit_checkpoints</c> for each tenant with rows in
    /// <paramref name="month"/>.
    /// </summary>
    /// <param name="month">The month, as its first day.</param>
    /// <param name="ct">Cancels the work; checkpoints already written stay written.</param>
    /// <returns>A task that completes when every tenant with rows in the month has its checkpoint.</returns>
    Task WriteAsync(DateOnly month, CancellationToken ct);
}
