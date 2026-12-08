namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Verifies the audit trail's hash chains (<c>05</c> §7): recomputes each tenant's chain from its latest checkpoint, or from the genesis when
/// it has none, and hands each verified head to <see cref="IAuditAnchor"/>.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Persistence.EfCore</c> for a context that implements <see cref="IAuditDbContext"/>. A hash that does not match, a
/// sealed row missing from <c>yaf_audit</c> or a checkpoint whose signature does not verify records the critical security event
/// <c>audit.chain_broken</c> for that tenant. The trail is tamper-evident, and only as strong as the anchor is out of reach of whoever can
/// alter the tables.
/// </remarks>
public interface IAuditChainVerifier
{
    /// <summary>Verifies the chain of every tenant once.</summary>
    /// <param name="ct">Cancels the verification between tenants.</param>
    /// <returns><see langword="true"/> when every chain verified; <see langword="false"/> when at least one is broken.</returns>
    Task<bool> VerifyAsync(CancellationToken ct);
}
