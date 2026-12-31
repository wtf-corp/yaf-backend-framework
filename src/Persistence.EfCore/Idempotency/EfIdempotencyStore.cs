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
/// now plus <see cref="IdempotencyOptions.Retention"/>. A row whose expiry has passed counts as absent, and storing replaces it.
/// </summary>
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

        // Tracked, so that StoreAsync replaces an expired row instead of adding a second one under its key.
        var row = await db.Set<IdempotencyRow>().FirstOrDefaultAsync(row => row.TenantId == tenant.Value && row.Key == key, ct)
            .ConfigureAwait(false);
        if (row is null || row.ExpiresAt <= timeProvider.GetUtcNow())
        {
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
        var now = timeProvider.GetUtcNow();
        var row = db.Set<IdempotencyRow>().Local.FirstOrDefault(row => row.TenantId == tenant.Value && row.Key == key);
        if (row is null)
        {
            row = new IdempotencyRow { TenantId = tenant.Value, Key = key };
            db.Add(row);
        }
        else if (row.ExpiresAt > now)
        {
            throw new InvalidOperationException(
                $"The key of {requestName} already holds a stored result that has not expired: store a result only after a claim found none.");
        }

        row.RequestName = requestName;
        row.PayloadHash = payloadHash.ToArray();

        // Copied, so that the row does not share the caller's buffer; a Result without a value stays null, never an empty bytea.
        row.Result = result.Value is { } value ? value.ToArray() : (ReadOnlyMemory<byte>?)null;
        row.Classification = result.Classification;
        row.ProtectedKeyId = result.ProtectedKeyId;
        row.CreatedAt = now;
        row.ExpiresAt = now + options.Value.Retention;

        // The change tracker holds the row until the unit of work saves; nothing is written here.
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
