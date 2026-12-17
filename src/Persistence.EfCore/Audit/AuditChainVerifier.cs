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
/// every anchor after the latest one must still be the seal at its sequence; from the latest checkpoint, or from the genesis hash when there
/// is none, each following seal must come next in sequence, link to the previous hash, have its audit row still in <c>yaf_audit</c> and carry
/// <see cref="AuditChain.Hash"/> of it. An anchor is a check, never a start: it is not signed (owner's decision of 2026-12-08). A tenant whose chain holds counts <c>yaf.audit.chain.verified</c>; one whose chain does not counts <c>yaf.audit.chain.broken</c> and records
/// <c>audit.chain_broken</c> (critical) for that tenant. Once every tenant is verified, the head of each intact chain is handed to
/// <see cref="IAuditAnchor"/>.
/// </summary>
/// <remarks>
/// Scoped, as the context and the key ring. It reads the rows of every tenant, so it runs only inside its caller's cross-tenant elevation.
/// The chain covers what is stored, ciphertext included, so a destroyed subject key does not break it. The anchors are written last (owner's
/// decision of 2026-12-16 on #1746): a run cancelled or failed before then has written none, and every tenant's verdict is in before any.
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

        // Every statement locks yaf_audit before yaf_audit_seals, the order yaf_drop_month takes them in (plan 0024, T1): one that held the
        // seals and asked for yaf_audit while the function held it and asked for the seals would deadlock with it. A lock is kept to the end
        // of a transaction, so this first statement reads yaf_audit before the seals are read, for a caller that runs the verifier inside one.
        var audit = (IAuditDbContext)_context;
        await audit.AuditRows.AsNoTracking().AnyAsync(ct).ConfigureAwait(false);
        var tenants = await audit.AuditSeals.AsNoTracking().Select(seal => seal.TenantId)
            .Union(audit.AuditCheckpoints.AsNoTracking().Select(checkpoint => checkpoint.TenantId))
            .Union(audit.AuditAnchors.AsNoTracking().Select(anchor => anchor.TenantId))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var heads = new List<(Guid Tenant, long Sequence, string Hash)>(tenants.Count);
        foreach (var tenant in tenants)
        {
            ct.ThrowIfCancellationRequested();
            if (await VerifyTenantAsync(audit, tenant, ct).ConfigureAwait(false) is { } head)
            {
                _verified.Add(1);
                heads.Add((tenant, head.Sequence, head.Hash));
                continue;
            }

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

        foreach (var (tenant, sequence, hash) in heads)
        {
            await _anchor.AnchorAsync(TenantId.From(tenant), sequence, hash, ct).ConfigureAwait(false);
        }

        return heads.Count == tenants.Count;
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

        // An anchor is not signed, so it starts nothing; one that is not the seal at its sequence breaks the chain, so a chain rewritten with
        // consistent hashes, or a forged anchor, shows. The seals recomputed below are the ones it is compared with.
        var checkpointed = sequence;
        if (await audit.AuditAnchors.AsNoTracking()
                .Where(anchor => anchor.TenantId == tenant && anchor.Sequence > checkpointed)
                .AnyAsync(
                    anchor => !audit.AuditSeals.Any(seal => seal.TenantId == tenant && seal.Sequence == anchor.Sequence && seal.Hash == anchor.Hash),
                    ct)
                .ConfigureAwait(false))
        {
            return null;
        }

        // From the rows, so that yaf_audit is named and locked first; the right join keeps a seal whose row is missing.
        var links =
            from link in audit.AuditRows.AsNoTracking().RightJoin(
                audit.AuditSeals.AsNoTracking(),
                row => new { row.Id, row.OccurredAt },
                seal => new { Id = seal.AuditId, seal.OccurredAt },
                (row, seal) => new { Seal = seal, Row = (AuditRow?)row })
            where link.Seal.TenantId == tenant && link.Seal.Sequence > sequence
            orderby link.Seal.Sequence
            select new { link.Seal.Sequence, link.Seal.PrevHash, link.Seal.Hash, link.Row };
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
