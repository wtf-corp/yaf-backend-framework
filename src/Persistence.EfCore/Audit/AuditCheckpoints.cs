using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Context;
using YAF.Application.Security.Protection;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Writes the signed checkpoints of a month of the audit trail (<c>05</c> §7, Retention by partition): it seals the rows that are safe to
/// seal, then, for each tenant with rows in the month, adds a <see cref="AuditCheckpointRow"/> with the sequence and hash of the tenant's last
/// seal in the month and the number of its rows there, signed with HMAC-SHA-256 under the current key of the <c>audit</c> ring over
/// <see cref="Canonical"/>. The verifier checks the signature alike.
/// </summary>
/// <remarks>
/// Scoped, as the context and the key ring. It begins no scope and no elevation: it runs only in its caller's, the system principal's
/// standing cross-tenant elevation (<c>09</c> §1 S7), and throws in any other context, so code that resolves it gains nothing. A month whose
/// rows are not all sealed after the sealer ran, because a transaction still holds the snapshot back, gets no checkpoint: it throws, and the
/// month must not be dropped.
/// </remarks>
internal sealed class AuditCheckpoints(
    YafDbContext context,
    IAuditSealer sealer,
    IKeyRing keyRing,
    IExecutionContextAccessor accessor,
    TimeProvider timeProvider) : IAuditCheckpoints
{
    public async Task WriteAsync(DateOnly month, CancellationToken ct)
    {
        if (month.Day != 1)
        {
            throw new ArgumentException("A month is given as its first day.", nameof(month));
        }

        if (!context.IsCrossTenant || accessor.Current.Actor.Kind != PrincipalKind.System)
        {
            throw new InvalidOperationException(
                "Audit checkpoints are written for every tenant: run them in the system principal's standing cross-tenant elevation.");
        }

        await sealer.SealAsync(ct).ConfigureAwait(false);

        var audit = (IAuditDbContext)context;
        var from = new DateTimeOffset(month.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = from.AddMonths(1);
        var rows = await audit.AuditRows.AsNoTracking()
            .Where(row => row.OccurredAt >= from && row.OccurredAt < to)
            .GroupBy(row => row.TenantId)
            .Select(tenant => new { Tenant = tenant.Key, Count = tenant.LongCount() })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var seals = audit.AuditSeals.AsNoTracking().Where(seal => seal.OccurredAt >= from && seal.OccurredAt < to);
        var keyId = keyRing.CurrentKeyId(KeyPurposes.Audit);
        var now = timeProvider.GetUtcNow();
        foreach (var tenant in rows)
        {
            var sealedCount = await seals.LongCountAsync(seal => seal.TenantId == tenant.Tenant, ct).ConfigureAwait(false);
            if (sealedCount != tenant.Count)
            {
                throw new InvalidOperationException(
                    $"{tenant.Count - sealedCount} audit rows of {month:yyyy-MM} are not sealed yet; write its checkpoints once they are.");
            }

            var last = await seals.Where(seal => seal.TenantId == tenant.Tenant)
                .OrderByDescending(seal => seal.Sequence)
                .Select(seal => new { seal.Sequence, seal.Hash })
                .FirstAsync(ct)
                .ConfigureAwait(false);
            var checkpoint = new AuditCheckpointRow
            {
                Id = Guid.CreateVersion7(now),
                TenantId = tenant.Tenant,
                Month = month,
                LastSequence = last.Sequence,
                LastHash = last.Hash,
                RowCount = tenant.Count,
                KeyId = keyId,
                CreatedAt = now,
            };
            checkpoint.Signature = Convert.ToHexStringLower(keyRing.Hmac(KeyPurposes.Audit, keyId, Canonical(checkpoint)));
            context.Add(checkpoint);
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The bytes a checkpoint's signature covers: its tenant, month, last sequence, last hash, row count and key id, in that order, as
    /// <see cref="Utf8JsonWriter"/> writes them without indentation.
    /// </summary>
    public static byte[] Canonical(AuditCheckpointRow checkpoint)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("tenant_id", checkpoint.TenantId);
            json.WriteString("month", checkpoint.Month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            json.WriteNumber("last_sequence", checkpoint.LastSequence);
            json.WriteString("last_hash", checkpoint.LastHash);
            json.WriteNumber("row_count", checkpoint.RowCount);
            json.WriteString("key_id", checkpoint.KeyId);
            json.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
