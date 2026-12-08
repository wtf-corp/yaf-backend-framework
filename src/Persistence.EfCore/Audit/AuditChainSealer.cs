using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using YAF.Application.Telemetry;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Links committed audit rows into each tenant's hash chain (<c>05</c> §7, Hash chain), in batches, each in a transaction of its own on the
/// scope's audit context: <see cref="IAuditRowSource"/> gives the rows that are safe to seal, in commit-safe order, under its lock, and for
/// each row a <see cref="AuditSealRow"/> is appended with the next sequence of its tenant and <see cref="AuditChain.Hash"/> of the tenant's
/// previous link. Nothing is updated in place. Each batch is one span <c>yaf.audit.seal</c> with <c>yaf.audit.sealed_rows</c>.
/// </summary>
/// <remarks>
/// Scoped, as the context it seals through. It runs only inside a cross-tenant elevation, since it links the rows of every tenant: the
/// <see cref="AuditSealerService"/> opens one standing elevation for the system principal; a caller of <see cref="IAuditSealer"/> opens its own.
/// </remarks>
internal sealed class AuditChainSealer(YafDbContext context, IAuditRowSource source) : IAuditSealer
{
    private const int BatchSize = 500;

    public Task<int> SealAsync(CancellationToken ct) => SealAsync(afterBatch: null, ct);

    // As SealAsync, calling afterBatch after each batch, so that the AuditSealerService beats its heartbeat while it drains a backlog.
    public async Task<int> SealAsync(Action? afterBatch, CancellationToken ct)
    {
        if (!context.IsCrossTenant)
        {
            throw new InvalidOperationException("The audit sealer links the rows of every tenant: run it inside a cross-tenant elevation.");
        }

        var total = 0;
        int count;
        do
        {
            count = await SealBatchAsync(ct).ConfigureAwait(false);
            total += count;
            afterBatch?.Invoke();
        }
        while (count == BatchSize);

        return total;
    }

    private async Task<int> SealBatchAsync(CancellationToken ct)
    {
        using var activity = UnitOfWorkTelemetry.Source.StartActivity(TelemetryCatalog.AuditSealSpan, ActivityKind.Internal);
        try
        {
            var count = await context.Database.CreateExecutionStrategy().ExecuteAsync(SealInTransactionAsync, ct).ConfigureAwait(false);
            activity?.SetTag("yaf.audit.sealed_rows", count);
            return count;
        }
        catch (Exception) when (activity is not null)
        {
            activity.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            context.ChangeTracker.Clear();
        }
    }

    private async Task<int> SealInTransactionAsync(CancellationToken ct)
    {
        context.ChangeTracker.Clear();
        var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var rows = await source.NextBatchAsync(BatchSize, ct).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                return 0;
            }

            // The heads are read after the row source's lock is held, so the seals another instance committed before are visible.
            var heads = new Dictionary<Guid, (long Sequence, string Hash)>();
            foreach (var row in rows)
            {
                if (!heads.TryGetValue(row.TenantId, out var head))
                {
                    head = await HeadAsync(row.TenantId, ct).ConfigureAwait(false);
                }

                var seal = new AuditSealRow
                {
                    AuditId = row.Id,
                    OccurredAt = row.OccurredAt,
                    TenantId = row.TenantId,
                    Sequence = head.Sequence + 1,
                    PrevHash = head.Hash,
                    Hash = AuditChain.Hash(head.Hash, row),
                };
                context.Add(seal);
                heads[row.TenantId] = (seal.Sequence, seal.Hash);
            }

            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return rows.Count;
        }
    }

    // The tenant's last link, or sequence 0 and the genesis hash for a chain not begun.
    private async Task<(long Sequence, string Hash)> HeadAsync(Guid tenant, CancellationToken ct)
    {
        var last = await ((IAuditDbContext)context).AuditSeals
            .Where(seal => seal.TenantId == tenant)
            .OrderByDescending(seal => seal.Sequence)
            .Select(seal => new { seal.Sequence, seal.Hash })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return last is null ? (0, AuditChain.Genesis) : (last.Sequence, last.Hash);
    }
}
