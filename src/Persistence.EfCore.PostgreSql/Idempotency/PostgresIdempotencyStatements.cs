using Microsoft.EntityFrameworkCore;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Idempotency;

namespace YAF.Persistence.EfCore.PostgreSql.Idempotency;

/// <summary>
/// The statement of <c>yaf_idempotency</c> on PostgreSQL (<c>04</c> §6; <c>08</c> §3 Idempotency; plan 0038, Q3, research §7), on the
/// context's connection and in its transaction. The key's lock is <c>pg_try_advisory_xact_lock(int, int)</c>: it returns at once with
/// <see langword="false"/> while another transaction holds it, so a second request with the key is in progress instead of waiting, and it
/// ends with the transaction, also through a transaction-mode pooler. The two-key form, with a class id of its own and <c>hashtext</c> of
/// the tenant and the key, keeps these locks apart from the single-key locks of the audit sealer, the migrator and the singleton workers.
/// Registered by <c>AddYafPostgres</c> for a context that implements <see cref="IIdempotencyDbContext"/>.
/// </summary>
/// <param name="db">The scope's unit-of-work context.</param>
internal sealed class PostgresIdempotencyStatements(YafDbContext db) : IIdempotencyStatements
{
    // "YAFI" in ASCII; the same in every process and version, as the lock of one key must be.
    private const int LockClass = 0x59414649;

    public async Task<bool> TryLockAsync(TenantId tenant, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        // Every value a parameter. Two keys with one hash share a lock: the second waits for nothing, it is told the key is in progress.
        return await db.Database.SqlQuery<bool>(
                $"SELECT pg_try_advisory_xact_lock({LockClass}, hashtext(CAST({tenant.Value} AS text) || '/' || {key})) AS \"Value\"")
            .SingleAsync(ct)
            .ConfigureAwait(false);
    }
}
