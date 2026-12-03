using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using YAF.Application.Security;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Tenancy;

/// <summary>
/// Enforces the tenant of the tenant-owned rows and the child rows of a save (<c>05</c> §2; Q4 of plan 0018): an added row without a tenant
/// gets the execution context's tenant; an added, modified or deleted row whose tenant, or whose stored tenant, is another one, and such a row
/// saved with no tenant in the context, throw <see cref="InvalidOperationException"/>. A child row's tenant is its shadow property
/// <c>TenantId</c>. Inside a cross-tenant elevation a row of any tenant may be written, and an added row keeps the tenant it carries; one
/// without a tenant is refused. Every refusal records <c>tenant.violation</c> (<c>09</c> §5) before it throws. The message names the entity
/// type, never an id.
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
            if (entry.Entity is ITenantOwnedMemento or IOwnedEntityMemento
                && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && Refusal(entry) is { } refusal)
            {
                // The recorder is resolved only for a refusal, from the scope the context was created in.
                context.GetService<ISecurityEventRecorder>().Record(new SecurityEvent
                {
                    Type = SecurityEventTypes.TenantViolation,
                    Severity = SecurityEventSeverity.Critical,
                    Outcome = SecurityEventOutcome.Denied,
                    Resource = entry.Metadata.DisplayName(),
                    Reason = "write",
                });
                throw new InvalidOperationException(refusal);
            }
        }
    }

    // Why the row may not be saved, or null when it may; an added row without a tenant gets the context's tenant on the way.
    private string? Refusal(EntityEntry entry)
    {
        var name = entry.Metadata.DisplayName();
        var property = entry.Property(TenantFilters.TenantId);
        if (services.TenantScope.IsCrossTenant)
        {
            return entry.State == EntityState.Added && (Guid)property.CurrentValue! == Guid.Empty
                ? $"A new row of {name} has no tenant; inside a cross-tenant elevation a new row must carry its tenant, so the save is refused."
                : null;
        }

        if (services.ExecutionContext.Current.TenantId?.Value is not { } tenant)
        {
            return $"A row of {name} cannot be saved: the execution context has no tenant.";
        }

        if (entry.State == EntityState.Added && (Guid)property.CurrentValue! == Guid.Empty)
        {
            property.CurrentValue = tenant;
        }

        return (Guid)property.CurrentValue! != tenant || (entry.State != EntityState.Added && (Guid)property.OriginalValue! != tenant)
            ? $"A row of {name} belongs to another tenant than the execution context; the save is refused."
            : null;
    }
}
