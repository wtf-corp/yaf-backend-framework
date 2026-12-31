using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using YAF.Application.Idempotency;
using YAF.Core.Ids;
using YAF.Infrastructure.Idempotency;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// Keeps idempotency keys in <c>yaf_idempotency</c> through the unit-of-work context (<c>04</c> §6; plan 0038, T12). A claim takes the key's
/// lock with the provider's <see cref="IIdempotencyStatements"/>, then reads the key's row; a stored result is added to the change tracker,
/// so the unit of work's flush writes it in the command's transaction and a rollback leaves none. The store sets the expiry to its clock's
/// now plus <see cref="IdempotencyOptions.Retention"/>. A row whose expiry has passed counts as absent: the claim
/// deletes it, and storing adds a new one.
/// </summary>
/// <remarks>
/// <see cref="IdempotencyPurgeJob"/> takes no key lock, yet cannot make a command that claimed an expired key fail. The claim deletes the
/// expired row in the command's transaction. A purge that deleted it first is waited for, and the claim's delete then finds nothing; a purge
/// that comes later waits for the command and passes over the deleted row. In both orders the command adds its row, which no purge that
/// began before the commit can see. When the command rolls back, the expired row is there again for the purge.
/// </remarks>
/// <param name="db">The unit-of-work context; it implements <see cref="IIdempotencyDbContext"/>.</param>
/// <param name="statements">The provider's statement on the context.</param>
/// <param name="timeProvider">Gives the time a row is stored and its expiry is compared with.</param>
/// <param name="options">Gives the retention of a stored row.</param>
internal sealed class EfIdempotencyStore(
    YafDbContext db, IIdempotencyStatements statements, TimeProvider timeProvider, IOptions<IdempotencyOptions> options) : IIdempotencyStore
{
    // The transaction of the unit of work whose rows the context tracks.
    private IDbContextTransaction? _transaction;

    public async ValueTask<IdempotencyClaim> ClaimAsync(
        TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(requestName);
        RequireUnitOfWork(requestName);
        if (!await statements.TryLockAsync(tenant, key, ct).ConfigureAwait(false))
        {
            return IdempotencyClaim.InProgress;
        }

        // Tracked, so that StoreAsync refuses a key whose row is live.
        var rows = db.Set<IdempotencyRow>().Where(row => row.TenantId == tenant.Value && row.Key == key);
        var row = await rows.FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            return IdempotencyClaim.None;
        }

        var now = timeProvider.GetUtcNow();
        if (row.ExpiresAt <= now)
        {
            // Deletes no row when the purge was first, which a tracked delete would report as a concurrency conflict.
            db.Entry(row).State = EntityState.Detached;
            await rows.Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            return IdempotencyClaim.None;
        }

        return row.RequestName == requestName && payloadHash.Span.SequenceEqual(row.PayloadHash.Span)
            ? IdempotencyClaim.Replay(new StoredIdempotencyResult(row.Result, row.Classification, row.ProtectedKeyId))
            : IdempotencyClaim.Reused;
    }

    public ValueTask StoreAsync(
        TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, StoredIdempotencyResult result, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentException.ThrowIfNullOrEmpty(requestName);
        ArgumentNullException.ThrowIfNull(result);
        RequireUnitOfWork(requestName);
        if (db.Set<IdempotencyRow>().Local.Any(row => row.TenantId == tenant.Value && row.Key == key))
        {
            throw new InvalidOperationException(
                $"The key of {requestName} already holds a stored result: store a result only after a claim found none.");
        }

        var now = timeProvider.GetUtcNow();

        // The change tracker holds the row until the unit of work saves; nothing is written here.
        db.Add(new IdempotencyRow
        {
            TenantId = tenant.Value,
            Key = key,
            RequestName = requestName,
            PayloadHash = payloadHash.ToArray(),

            // Copied, so that the row does not share the caller's buffer; a Result without a value stays null, never an empty bytea.
            Result = result.Value is { } value ? value.ToArray() : (ReadOnlyMemory<byte>?)null,
            Classification = result.Classification,
            ProtectedKeyId = result.ProtectedKeyId,
            CreatedAt = now,
            ExpiresAt = now + options.Value.Retention,
        });
        return ValueTask.CompletedTask;
    }

    // Also lets go of the rows of an earlier unit of work of the scope: it may have rolled back, and others may have changed them since.
    private void RequireUnitOfWork(string requestName)
    {
        if (!db.InUnitOfWork)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: the key of {requestName} is claimed and stored in the unit of work of the "
                + "command, never in a query or outside one.");
        }

        if (_transaction == db.UnitOfWorkTransaction)
        {
            return;
        }

        foreach (var entry in db.ChangeTracker.Entries<IdempotencyRow>().ToList())
        {
            entry.State = EntityState.Detached;
        }

        _transaction = db.UnitOfWorkTransaction;
    }
}
