using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using YAF.Application.Context;
using YAF.Persistence.EfCore.Tenancy;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Adds one <see cref="AuditRow"/> to the save for each added, modified or deleted audited entity (<c>05</c> §7; Q9): an aggregate's data
/// class or a child's without <see cref="NotAuditedAttribute"/>, or a class marked <see cref="AuditedAttribute"/>. The rows go into the
/// save's batch, so into its transaction, and take no lock. Registered only for a context that implements <see cref="IAuditDbContext"/>,
/// after the stamping, tenant and versioning interceptors, so that a row records the stamps, tenant and version the save writes.
/// </summary>
/// <remarks>
/// A row gets a version 7 id, the current time, the entity's tenant, the actor, initiator, origin and correlation id of the execution
/// context, and the current activity's trace id, or else the context's trace parent's. A save without an execution context throws
/// <see cref="MissingExecutionContextException"/>.
/// </remarks>
internal sealed class AuditInterceptor(IYafDbContextServices services) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Audit(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        Audit(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static bool IsAudited(Type type) => type.IsDefined(typeof(AuditedAttribute), inherit: false)
        || ((typeof(AggregateData).IsAssignableFrom(type) || typeof(OwnedEntityData).IsAssignableFrom(type))
            && !type.IsDefined(typeof(NotAuditedAttribute), inherit: false));

    private static string Operation(EntityState state) => state switch
    {
        EntityState.Added => "insert",
        EntityState.Modified => "update",
        _ => "delete",
    };

    private static Guid EntityId(EntityEntry entry) => entry.Metadata.FindPrimaryKey()?.Properties is [var key]
        && entry.Property(key.Name).CurrentValue is Guid id
            ? id
            : throw new InvalidOperationException($"{entry.Metadata.DisplayName()} is audited but its key is not one Guid.");

    // A principal written <kind>:<id>: a user's id, a service's name or the system principal's reason; the anonymous caller has no id.
    private static string Name(PrincipalKind kind, string? id)
    {
        var name = kind switch
        {
            PrincipalKind.User => "user",
            PrincipalKind.Service => "service",
            PrincipalKind.System => "system",
            _ => "anonymous",
        };
        return id is null ? name : $"{name}:{id}";
    }

    // The tenant the save writes the entity under, which the tenant interceptor has checked; the context's for an entity without one.
    private static Guid Tenant(EntityEntry entry, IExecutionContext current) =>
        entry.Metadata.FindProperty(TenantFilters.TenantId) is not null ? (Guid)entry.Property(TenantFilters.TenantId).CurrentValue!
        : current.TenantId?.Value ?? throw new InvalidOperationException(
            $"A change of {entry.Metadata.DisplayName()} cannot be audited: it has no tenant and the execution context has none.");

    private void Audit(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var current = services.ExecutionContext.Current;
        var now = services.TimeProvider.GetUtcNow();
        var traceId = (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.TraceId.ToHexString() : null)
            ?? (current.TraceParent is { Length: >= 35 } parent ? parent[3..35] : null);
        var rows = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && IsAudited(entry.Metadata.ClrType))
            .Select(entry => new AuditRow
            {
                Id = Guid.CreateVersion7(now),
                TenantId = Tenant(entry, current),
                OccurredAt = now,
                Actor = Name(current.Actor.Kind, current.Actor.UserId?.Value.ToString() ?? current.Actor.Name),
                Initiator = current.Initiator is { } initiator ? Name(initiator.Kind, initiator.Id.Value.ToString()) : null,
                Origin = current.Origin,
                CorrelationId = current.CorrelationId.Value,
                TraceId = traceId,
                Entity = AuditChanges.EntityName(entry.Metadata.ClrType),
                EntityId = EntityId(entry),
                Operation = Operation(entry.State),
                Changes = AuditChanges.Of(entry),
            })
            .ToList();
        context.AddRange(rows);
    }
}
