using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Core.Ids;
using YAF.Infrastructure.Processes;

namespace YAF.Persistence.EfCore.Processes;

/// <summary>
/// Keeps process state in <c>yaf_process_state</c> through the unit-of-work context (<c>04</c> §9; plan 0032, T50). The provider's
/// <see cref="IProcessStateLocks"/> inserts and locks a row in the unit of work's transaction; the store attaches the locked row to the
/// context, so <see cref="Save"/> is written by the unit of work's <c>SaveChanges</c> behind the tenant interceptor. Every call reaches only
/// the execution context's own tenant, not its additional tenants and not, inside an elevation, another one.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IProcessDbContext"/>.</param>
/// <param name="locks">The provider's statements on the context.</param>
/// <param name="timeProvider">Gives the time a process is created and saved.</param>
internal sealed class EfProcessStateStore(YafDbContext db, IProcessStateLocks locks, TimeProvider timeProvider) : IProcessStateStore
{
    // The rows locked in _transaction, by tenant, type and key: the lock makes each the newest state there is until the transaction ends.
    private readonly Dictionary<(Guid Tenant, string Type, string Key), ProcessStateRow> _held = [];
    private IDbContextTransaction? _transaction;

    public async ValueTask<StoredProcess?> LoadForUpdateAsync(string type, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentException.ThrowIfNullOrEmpty(key);
        RequireUnitOfWork(type);

        // Without a tenant the context reaches no process, as its tenant filter reads no row.
        return db.CurrentTenantId is { } tenant && await LockAsync(tenant, type, key, ct).ConfigureAwait(false) is { } row ? Stored(row) : null;
    }

    public async ValueTask<(StoredProcess Process, bool Created)> CreateForUpdateAsync(string type, string key, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(type);
        ArgumentException.ThrowIfNullOrEmpty(key);
        RequireUnitOfWork(type);
        RequireKeyThatFits(type, key);
        if (db.CurrentTenantId is not { } tenant)
        {
            throw new InvalidOperationException($"A process of {type} cannot be created: the execution context has no tenant.");
        }

        var now = timeProvider.GetUtcNow();
        var created = !_held.ContainsKey((tenant, type, key)) && await locks.TryInsertAsync(
            new ProcessStateRow
            {
                Id = Guid.CreateVersion7(now),
                TenantId = tenant,
                ProcessType = type,
                CorrelationKey = key,
                CreatedAt = now,
                UpdatedAt = now,
            },
            ct).ConfigureAwait(false);
        var row = await LockAsync(tenant, type, key, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The process of {type} was removed by another transaction while it was being created.");
        return (Stored(row), created);
    }

    public void Save(StoredProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        RequireUnitOfWork(process.Type);
        if (db.CurrentTenantId is not { } tenant || !_held.TryGetValue((tenant, process.Type, process.Key), out var row))
        {
            throw new InvalidOperationException(
                $"A process of {process.Type} cannot be saved: this unit of work did not load or create it, so it does not hold its lock.");
        }

        row.Data = process.Data;
        row.Status = process.Status;
        row.Version++;
        row.UpdatedAt = timeProvider.GetUtcNow();

        // The change tracker compares the row when the unit of work saves; nothing is written here.
    }

    private static StoredProcess Stored(ProcessStateRow row) => new(row.ProcessType, row.CorrelationKey, row.Data, row.Status, row.Version);

    private async Task<ProcessStateRow?> LockAsync(Guid tenant, string type, string key, CancellationToken ct)
    {
        // A row this unit of work holds is not read again: it may carry a save that is not flushed yet.
        if (_held.TryGetValue((tenant, type, key), out var held))
        {
            return held;
        }

        var row = await locks.LockAsync(TenantId.From(tenant), type, key, ct).ConfigureAwait(false);
        if (row is not null)
        {
            db.Attach(row);
            _held.Add((tenant, type, key), row);
        }

        return row;
    }

    // Also lets go of the rows of an earlier unit of work of the scope: their locks ended with it, and others may have changed them since.
    private void RequireUnitOfWork(string type)
    {
        if (!db.InUnitOfWork)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: a process of {type} is read and saved in the unit of work that handles its "
                + "message, never in a query or outside one.");
        }

        if (_transaction == db.UnitOfWorkTransaction)
        {
            return;
        }

        foreach (var row in _held.Values)
        {
            db.Entry(row).State = EntityState.Detached;
        }

        _held.Clear();
        _transaction = db.UnitOfWorkTransaction;
    }

    // The database would refuse a longer key with an error of its own, which aborts the transaction. The key may be personal data, so the
    // message gives its length only.
    private void RequireKeyThatFits(string type, string key)
    {
        var limit = db.Model.FindEntityType(typeof(ProcessStateRow))!.FindProperty(nameof(ProcessStateRow.CorrelationKey))!.GetMaxLength();
        if (key.Length > limit)
        {
            throw new ArgumentException($"The correlation key of a process of {type} has {key.Length} characters; at most {limit} are stored.", nameof(key));
        }
    }
}
