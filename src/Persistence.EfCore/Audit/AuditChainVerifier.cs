using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Verifies each tenant's audit chain (<c>05</c> §7): every checkpoint of the tenant must carry a valid signature under the <c>audit</c> ring;
/// every anchor after the latest one must still be the seal at its sequence; from the latest anchor, else the latest checkpoint, else the
/// genesis hash, each following seal must come next in sequence, link to the previous hash, have its audit row still in <c>yaf_audit</c> and
/// carry <see cref="AuditChain.Hash"/> of it. A tenant whose chain holds counts <c>yaf.audit.chain.verified</c> and has its head handed to
/// <see cref="IAuditAnchor"/>; one whose chain does not counts <c>yaf.audit.chain.broken</c> and records <c>audit.chain_broken</c>
/// (critical) for that tenant.
/// </summary>
/// <remarks>
/// Scoped, as the context and the key ring. It reads the rows of every tenant, so it runs only inside its caller's cross-tenant elevation.
/// The chain covers what is stored, ciphertext included, so a destroyed subject key does not break it.
/// </remarks>
internal sealed class AuditChainVerifier : IAuditChainVerifier
{
    private readonly YafDbContext _context;
    private readonly IKeyRing _keyRing;
    private readonly ISecurityEventRecorder _recorder;
    private readonly IAuditAnchor _anchor;
    private readonly Meter _meter;
    private readonly Counter<long> _verified;
    private readonly Counter<long> _broken;

    public AuditChainVerifier(YafDbContext context, IKeyRing keyRing, ISecurityEventRecorder recorder, IMeterFactory meterFactory, IAuditAnchor anchor)
    {
        _anchor = anchor;
        _context = context;
        _keyRing = keyRing;
        _recorder = recorder;
        _meter = UnitOfWorkTelemetry.CreateMeter(meterFactory);
        _verified = _meter.CreateCounter<long>(TelemetryCatalog.AuditChainVerifiedMetric, description: "Tenant audit chains that verified.");
        _broken = _meter.CreateCounter<long>(TelemetryCatalog.AuditChainBrokenMetric, description: "Tenant audit chains found broken.");
    }

    public async Task<bool> VerifyAsync(CancellationToken ct)
    {
        if (!_context.IsCrossTenant)
        {
            throw new InvalidOperationException("The audit verifier reads the chains of every tenant: run it inside a cross-tenant elevation.");
        }

        var audit = (IAuditDbContext)_context;
        var tenants = await audit.AuditSeals.AsNoTracking().Select(seal => seal.TenantId)
            .Union(audit.AuditCheckpoints.AsNoTracking().Select(checkpoint => checkpoint.TenantId))
            .Union(audit.AuditAnchors.AsNoTracking().Select(anchor => anchor.TenantId))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var intact = true;
        foreach (var tenant in tenants)
        {
            ct.ThrowIfCancellationRequested();
            if (await VerifyTenantAsync(audit, tenant, ct).ConfigureAwait(false) is { } head)
            {
                _verified.Add(1);
                await _anchor.AnchorAsync(TenantId.From(tenant), head.Sequence, head.Hash, ct).ConfigureAwait(false);
                continue;
            }

            intact = false;
            _broken.Add(1);
            _recorder.Record(new SecurityEvent
            {
                Type = SecurityEventTypes.AuditChainBroken,
                Severity = SecurityEventSeverity.Critical,
                Outcome = SecurityEventOutcome.Failure,
                Tenant = TenantId.From(tenant),
                Resource = _context.GetType().Name,
            });
        }

        return intact;
    }

    // The verified head of the tenant's chain, or null when the chain is broken.
    private async Task<(long Sequence, string Hash)?> VerifyTenantAsync(IAuditDbContext audit, Guid tenant, CancellationToken ct)
    {
        var checkpoints = await audit.AuditCheckpoints.AsNoTracking()
            .Where(checkpoint => checkpoint.TenantId == tenant)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (!checkpoints.All(IsSigned))
        {
            return null;
        }

        var start = checkpoints.MaxBy(checkpoint => checkpoint.LastSequence);
        var (sequence, hash) = start is null ? (0L, AuditChain.Genesis) : (start.LastSequence, start.LastHash);

        // An anchor is not signed: one that is not the seal at its sequence breaks the chain, so a rewritten chain or a forged anchor shows.
        var checkpointed = sequence;
        var anchors = audit.AuditAnchors.AsNoTracking().Where(anchor => anchor.TenantId == tenant && anchor.Sequence > checkpointed);
        if (await anchors.AnyAsync(
                anchor => !audit.AuditSeals.Any(seal => seal.TenantId == tenant && seal.Sequence == anchor.Sequence && seal.Hash == anchor.Hash), ct)
            .ConfigureAwait(false))
        {
            return null;
        }

        var latest = await anchors.OrderByDescending(anchor => anchor.Sequence).Select(anchor => new { anchor.Sequence, anchor.Hash })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (latest is not null)
        {
            (sequence, hash) = (latest.Sequence, latest.Hash);
        }
        var links =
            from seal in audit.AuditSeals.AsNoTracking()
            join row in audit.AuditRows.AsNoTracking()
                on new { Id = seal.AuditId, seal.OccurredAt } equals new { row.Id, row.OccurredAt } into rows
            from row in rows.DefaultIfEmpty()
            where seal.TenantId == tenant && seal.Sequence > sequence
            orderby seal.Sequence
            select new { seal.Sequence, seal.PrevHash, seal.Hash, Row = (AuditRow?)row };
        await foreach (var link in links.AsAsyncEnumerable().WithCancellation(ct).ConfigureAwait(false))
        {
            if (link.Sequence != sequence + 1 || link.PrevHash != hash || link.Row is null || AuditChain.Hash(hash, link.Row) != link.Hash)
            {
                return null;
            }

            (sequence, hash) = (link.Sequence, link.Hash);
        }

        return (sequence, hash);
    }

    // Whether the checkpoint's signature is the HMAC of its canonical form under the key it names; a key no longer in the ring fails it.
    private bool IsSigned(AuditCheckpointRow checkpoint)
    {
        byte[] expected;
        try
        {
            expected = _keyRing.Hmac(KeyPurposes.Audit, checkpoint.KeyId, AuditCheckpoints.Canonical(checkpoint));
        }
        catch (CryptographicException)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(Convert.ToHexStringLower(expected)), Encoding.ASCII.GetBytes(checkpoint.Signature));
    }
}
