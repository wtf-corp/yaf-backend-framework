using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Records a verified head of a tenant's audit chain where whoever can alter the tables cannot (<c>05</c> §7). The default writes a row to
/// <c>yaf_audit_anchor</c> and a log line; register another implementation to write elsewhere, such as object storage with object lock.
/// </summary>
/// <remarks>The trail is only as strong as the anchor is out of reach. An implementation records ids and hashes only, never row contents.</remarks>
public interface IAuditAnchor
{
    /// <summary>Records the verified head of <paramref name="tenant"/>'s chain.</summary>
    /// <param name="tenant">The tenant whose chain was verified.</param>
    /// <param name="sequence">The sequence of the head.</param>
    /// <param name="hash">The hash of the head, as 64 lower-case hexadecimal digits.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the head is recorded.</returns>
    Task AnchorAsync(TenantId tenant, long sequence, string hash, CancellationToken ct);
}
