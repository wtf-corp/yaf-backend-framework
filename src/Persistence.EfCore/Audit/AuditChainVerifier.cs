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
/// from the latest one, or from the genesis hash when there is none, each following seal must come next in sequence, link to the previous
/// hash, have its audit row still in <c>yaf_audit</c> and carry <see cref="AuditChain.Hash"/> of it. A tenant whose chain holds counts
/// <c>yaf.audit.chain.verified</c>; one whose chain does not counts <c>yaf.audit.chain.broken</c> and records <c>audit.chain_broken</c>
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
    private readonly Meter _meter;
    private readonly Counter<long> _verified;
    private readonly Counter<long> _broken;

    public AuditChainVerifier(YafDbContext context, IKeyRing keyRing, ISecurityEventRecorder recorder, IMeterFactory meterFactory)
    {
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
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var intact = true;
        foreach (var tenant in tenants)
        {
            ct.ThrowIfCancellationRequested();
            if (await VerifyTenantAsync(audit, tenant, ct).ConfigureAwait(false))
            {
                _verified.Add(1);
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

    private async Task<bool> VerifyTenantAsync(IAuditDbContext audit, Guid tenant, CancellationToken ct)
    {
        var checkpoints = await audit.AuditCheckpoints.AsNoTracking()
            .Where(checkpoint => checkpoint.TenantId == tenant)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (!checkpoints.All(IsSigned))
        {
            return false;
        }

        var start = checkpoints.MaxBy(checkpoint => checkpoint.LastSequence);
        var (sequence, hash) = start is null ? (0L, AuditChain.Genesis) : (start.LastSequence, start.LastHash);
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
                return false;
            }

            (sequence, hash) = (link.Sequence, link.Hash);
        }

        return true;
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
