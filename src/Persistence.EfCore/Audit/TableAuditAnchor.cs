using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;
using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// The default <see cref="IAuditAnchor"/> (<c>05</c> §7): appends a <see cref="AuditAnchorRow"/> to <c>yaf_audit_anchor</c> and logs event
/// 2008 <c>AuditChainHead</c> with the tenant id, the sequence and the hash of the head, nothing of the rows.
/// </summary>
/// <remarks>
/// Scoped, on the context whose chain the verifier verified, in its caller's cross-tenant elevation. The table is append-only for the runtime
/// role, and only as far out of reach as the database: an anchor the app registers replaces this one.
/// </remarks>
internal sealed partial class TableAuditAnchor(YafDbContext context, TimeProvider timeProvider, ILogger<TableAuditAnchor> logger) : IAuditAnchor
{
    public async Task AnchorAsync(TenantId tenant, long sequence, string hash, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        context.Add(new AuditAnchorRow
        {
            Id = Guid.CreateVersion7(now),
            TenantId = tenant.Value,
            Sequence = sequence,
            Hash = hash,
            AnchoredAt = now,
        });
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        Log.AuditChainHead(logger, tenant.Value, sequence, hash);
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.AuditChainHead, EventName = nameof(TelemetryCatalog.AuditChainHead), Level = LogLevel.Information,
            Message = "Anchored the audit chain head of tenant {Tenant} at sequence {Sequence}: {Hash}")]
        public static partial void AuditChainHead(ILogger logger, Guid tenant, long sequence, string hash);
    }
}
