using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace YAF.Persistence.EfCore.Interceptors;

/// <summary>
/// Gives every added or modified aggregate root row of a save a new version (UUIDv7) and leaves its original value, the one the row was
/// loaded with, in the change tracker (<c>05</c> §2). A root versioned in a transaction keeps that version on the transaction's later
/// flushes (<c>04</c> §6).
/// </summary>
internal sealed class VersioningInterceptor : SaveChangesInterceptor
{
    // Each root this interceptor versioned inside a transaction, with that transaction's id.
    private readonly Dictionary<AggregateData, Guid> _versionedIn = new(ReferenceEqualityComparer.Instance);

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Version(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Version(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Version(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var transaction = context.Database.CurrentTransaction?.TransactionId;
        foreach (var entry in context.ChangeTracker.Entries<AggregateData>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)
                || (transaction is not null && _versionedIn.TryGetValue(entry.Entity, out var versionedIn) && versionedIn == transaction))
            {
                continue;
            }

            entry.Property(data => data.Version).CurrentValue = Guid.CreateVersion7();
            if (transaction is not null)
            {
                _versionedIn[entry.Entity] = transaction.Value;
            }
        }
    }
}
