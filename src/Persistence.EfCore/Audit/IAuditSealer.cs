namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Links committed audit rows into each tenant's hash chain (<c>05</c> §7, Hash chain): for each row it appends to <c>yaf_audit_seals</c> the
/// row's sequence in its tenant's chain and <c>SHA-256(prev_hash ‖ canonical JSON of the row)</c>. Nothing is updated in place.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore</c> for a context that implements <see cref="IAuditDbContext"/>, which runs it every
/// <see cref="AuditOptions.SealInterval"/>. Call it directly to seal at once, as a test does before verifying.
/// </remarks>
public interface IAuditSealer
{
    /// <summary>Seals, batch after batch, the rows that are safe to seal when it runs.</summary>
    /// <param name="ct">Cancels the run between batches; the batches already sealed stay sealed.</param>
    /// <returns>The number of rows sealed; zero when none was sealable or another instance was sealing.</returns>
    Task<int> SealAsync(CancellationToken ct);
}
