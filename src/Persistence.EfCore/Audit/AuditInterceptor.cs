using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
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
/// <see cref="MissingExecutionContextException"/>. The members of an entity stored in clear are sealed for the row by the context's
/// <see cref="IFieldProtector"/>, which may resolve a subject key, so a synchronous save of such an entity is refused instead (plan 0023,
/// T39, deviation of 2026-12-07).
/// </remarks>
internal sealed class AuditInterceptor(IYafDbContextServices services) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        var pending = Prepare(eventData.Context);
        if (pending.FirstOrDefault(change => change.Changes.ProtectedFields.Count > 0) is { Row: var row })
        {
            throw new InvalidOperationException(
                $"{row.Entity} has personal members stored in clear, which the audit trail encrypts with a key that is resolved "
                + "asynchronously: save it with SaveChangesAsync.");
        }

        Add(eventData.Context, pending);
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        var pending = Prepare(eventData.Context);
        var sealing = pending.Where(change => change.Changes.ProtectedFields.Count > 0).ToList();
        if (sealing.Count > 0)
        {
            await Protector(eventData.Context!, sealing[0].Row.Entity)
                .ProtectAsync([.. sealing.Select(change => new ProtectedRow(change.Changes, TenantId.From(change.Row.TenantId)))], cancellationToken)
                .ConfigureAwait(false);
        }

        Add(eventData.Context, pending);
        return result;
    }

    // The scoped field protector of the context's application services; none fails the save, as no clear value is written.
    private static IFieldProtector Protector(DbContext context, string entity)
        => context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider?.GetService<IFieldProtector>()
            ?? throw new InvalidOperationException(
                $"{entity} has personal members stored in clear, which the audit trail encrypts, but {context.GetType().Name} has no "
                + $"{nameof(IFieldProtector)}.");

    private static void Add(DbContext? context, List<(AuditRow Row, AuditChanges Changes)> pending)
    {
        foreach (var (row, changes) in pending)
        {
            row.Changes = changes.ToJson();
        }

        context?.AddRange(pending.Select(change => change.Row));
    }

    // Whether a class is audited; ProtectionRegistration decides by it too, so that the two cannot drift (plan 0026, T2).
    internal static bool IsAudited(Type type) => type.IsDefined(typeof(AuditedAttribute), inherit: false)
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

    // An audit row for each audited change, with its changes, whose members stored in clear are not sealed yet.
    private List<(AuditRow Row, AuditChanges Changes)> Prepare(DbContext? context)
    {
        if (context is null)
        {
            return [];
        }

        var current = services.ExecutionContext.Current;
        var now = services.TimeProvider.GetUtcNow();
        var traceId = (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.TraceId.ToHexString() : null)
            ?? (current.TraceParent is { Length: >= 35 } parent ? parent[3..35] : null);
        return [.. context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && IsAudited(entry.Metadata.ClrType))
            .Select(entry =>
            {
                var row = new AuditRow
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
                };
                return (row, AuditChanges.Of(entry, row.Id));
            })];
    }
}
