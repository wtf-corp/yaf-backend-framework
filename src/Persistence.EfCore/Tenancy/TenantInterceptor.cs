using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Tenancy;

/// <summary>
/// Enforces the tenant of the tenant-owned rows and the child rows of a save (<c>05</c> §2; Q4 of plan 0018): an added row without a tenant
/// gets the execution context's tenant; an added or modified row whose tenant, or whose stored tenant, is another one, and such a row saved with
/// no tenant in the context, throw <see cref="InvalidOperationException"/>. A child row's tenant is its shadow property <c>TenantId</c>. The
/// message names the entity type, never an id.
/// </summary>
internal sealed class TenantInterceptor(IYafDbContextServices services) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Enforce(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Enforce(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Enforce(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is ITenantOwnedMemento or IOwnedEntityMemento && entry.State is EntityState.Added or EntityState.Modified)
            {
                Enforce(entry);
            }
        }
    }

    private void Enforce(EntityEntry entry)
    {
        var tenant = services.ExecutionContext.Current.TenantId?.Value
            ?? throw new InvalidOperationException(
                $"A row of {entry.Metadata.DisplayName()} cannot be saved: the execution context has no tenant.");
        var property = entry.Property(TenantFilters.TenantId);
        if (entry.State == EntityState.Added && (Guid)property.CurrentValue! == Guid.Empty)
        {
            property.CurrentValue = tenant;
        }

        if ((Guid)property.CurrentValue! != tenant || (entry.State == EntityState.Modified && (Guid)property.OriginalValue! != tenant))
        {
            throw new InvalidOperationException(
                $"A row of {entry.Metadata.DisplayName()} belongs to another tenant than the execution context; the save is refused.");
        }
    }
}
