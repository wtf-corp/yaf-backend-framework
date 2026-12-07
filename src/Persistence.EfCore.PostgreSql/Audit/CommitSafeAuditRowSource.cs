using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore.Audit;

namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// Reads the next unsealed audit rows in commit-safe order (<c>05</c> §7, Hash chain; research §2): only rows whose <c>xact_id</c> lies below
/// the <c>xmin</c> of the current snapshot, so every transaction that could still write a row with a smaller id has ended, ordered by
/// <c>(xact_id, id)</c>. It takes <c>pg_try_advisory_xact_lock</c> in the caller's transaction first, so that two instances never seal at
/// once, and returns nothing when another instance holds it. Registered by <c>AddYafPostgres</c> for a context that implements
/// <see cref="IAuditDbContext"/>.
/// </summary>
internal sealed class CommitSafeAuditRowSource(YafDbContext context) : IAuditRowSource
{
    public async Task<IReadOnlyList<AuditRow>> NextBatchAsync(int maxRows, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"{context.GetType().FullName} has no transaction: begin one before reading audit rows to seal, and append the seals in it.");
        }

        var audit = (IAuditDbContext)context;
        var lockKey = LockKey(context);

        // Null when another instance holds the lock. The bound is taken in this statement; the rows are read by the next, whose snapshot is
        // later: every transaction below the bound had ended before it, so its rows are visible there and no row below it can still appear.
        var bound = await context.Database.SqlQuery<long?>(
                $"SELECT CASE WHEN pg_try_advisory_xact_lock({lockKey}) THEN pg_snapshot_xmin(pg_current_snapshot())::text::bigint END AS \"Value\"")
            .SingleAsync(ct)
            .ConfigureAwait(false);
        if (bound is not { } xmin)
        {
            return [];
        }

        var seals = audit.AuditSeals;
        return await audit.AuditRows
            .AsNoTracking()
            .Where(row => row.XactId < xmin && !seals.Any(seal => seal.AuditId == row.Id && seal.OccurredAt == row.OccurredAt))
            .OrderBy(row => row.XactId)
            .ThenBy(row => row.Id)
            .Take(maxRows)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    // One lock per audit table, whichever context reads it; advisory locks are scoped to the database already.
    private static long LockKey(YafDbContext context)
    {
        var table = context.Model.FindEntityType(typeof(AuditRow))!.GetSchemaQualifiedTableName();
        return BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes($"yaf.audit-sealer/{table}")));
    }
}
