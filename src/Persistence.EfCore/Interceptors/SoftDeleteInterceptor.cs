using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Interceptors;

/// <summary>
/// Turns the removal of a soft-deletable row into an update of its deleted stamps (<c>05</c> §2): the row stays in the store, with the time
/// from the clock and the initiator when there is one, else the acting user, else <see cref="Guid.Empty"/>, as
/// <see cref="StampingInterceptor"/> records them. The removal of any other row stays a delete.
/// </summary>
internal sealed class SoftDeleteInterceptor(IYafDbContextServices services) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        MarkDeleted(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        MarkDeleted(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void MarkDeleted(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var removed = context.ChangeTracker.Entries<ISoftDeletableMemento>().Where(entry => entry.State == EntityState.Deleted).ToList();
        if (removed.Count == 0)
        {
            return;
        }

        var current = services.ExecutionContext.Current;
        var by = current.Initiator?.Id.Value ?? current.Actor.UserId?.Value ?? Guid.Empty;
        var at = services.TimeProvider.GetUtcNow();
        foreach (var entry in removed)
        {
            // Unchanged first, so that the update writes the two stamps (and what the later interceptors add), not every column.
            entry.State = EntityState.Unchanged;
            entry.Property(nameof(ISoftDeletableMemento.DeletedAt)).CurrentValue = at;
            entry.Property(nameof(ISoftDeletableMemento.DeletedBy)).CurrentValue = by;
        }
    }
}
