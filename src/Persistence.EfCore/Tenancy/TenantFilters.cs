using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Tenancy;

/// <summary>
/// Adds the named query filters of <c>05</c> §2 and §4: <c>tenant</c> to every tenant-owned entity type, which keeps the rows of the
/// context's tenant and of its additional tenants, or every row inside a cross-tenant elevation; and <c>softDelete</c> to every soft-deletable
/// entity type, which keeps the rows that are not deleted. Without a tenant in the context the tenant filter matches no row. Every child entity
/// type (<see cref="IOwnedEntityMemento"/>) gets the shadow property <c>TenantId</c>, which the tenant interceptor fills, and the same
/// <c>tenant</c> filter on it (Q4 of plan 0018); its data class has no such member.
/// </summary>
/// <remarks>
/// The filters name members of the context being configured; EF Core evaluates them against the context that runs the query (research §7).
/// A filter can only be set on the root of a hierarchy, so derived and owned entity types get none of their own. An owned child type gets the
/// shadow property and is filtered through its owner.
/// </remarks>
internal static class TenantFilters
{
    /// <summary>The name of the filter on the tenant.</summary>
    public const string Tenant = "tenant";

    /// <summary>The name of the filter on the deleted stamp.</summary>
    public const string SoftDelete = "softDelete";

    /// <summary>The name of the tenant's property: a member of a tenant-owned data class, a shadow property of a child's.</summary>
    public const string TenantId = nameof(ITenantOwnedMemento.TenantId);

    private static readonly MethodInfo s_tenantFilter =
        typeof(TenantFilters).GetMethod(nameof(TenantFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_childTenantFilter =
        typeof(TenantFilters).GetMethod(nameof(ChildTenantFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_softDeleteFilter =
        typeof(TenantFilters).GetMethod(nameof(SoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(type => type.BaseType is null).ToList())
        {
            var clrType = entityType.ClrType;
            if (typeof(IOwnedEntityMemento).IsAssignableFrom(clrType))
            {
                _ = entityType.FindProperty(TenantId) ?? entityType.AddProperty(TenantId, typeof(Guid));
            }

            if (entityType.IsOwned())
            {
                continue;
            }

            if (typeof(IOwnedEntityMemento).IsAssignableFrom(clrType))
            {
                var filter = (LambdaExpression)s_childTenantFilter.MakeGenericMethod(clrType).Invoke(null, [context])!;
                modelBuilder.Entity(clrType).HasQueryFilter(Tenant, filter);
            }

            if (typeof(ITenantOwnedMemento).IsAssignableFrom(clrType))
            {
                var filter = (LambdaExpression)s_tenantFilter.MakeGenericMethod(clrType).Invoke(null, [context])!;
                modelBuilder.Entity(clrType).HasQueryFilter(Tenant, filter);
            }

            if (typeof(ISoftDeletableMemento).IsAssignableFrom(clrType))
            {
                var filter = (LambdaExpression)s_softDeleteFilter.MakeGenericMethod(clrType).Invoke(null, null)!;
                modelBuilder.Entity(clrType).HasQueryFilter(SoftDelete, filter);
            }
        }
    }

    private static Expression<Func<TData, bool>> TenantFilter<TData>(YafDbContext context)
        where TData : class, ITenantOwnedMemento
        => data => context.IsCrossTenant
            || data.TenantId == context.CurrentTenantId
            || context.AdditionalTenantIds.Contains(data.TenantId);

    private static Expression<Func<TData, bool>> ChildTenantFilter<TData>(YafDbContext context)
        where TData : class, IOwnedEntityMemento
        => data => context.IsCrossTenant
            || EF.Property<Guid>(data, TenantId) == context.CurrentTenantId
            || context.AdditionalTenantIds.Contains(EF.Property<Guid>(data, TenantId));

    private static Expression<Func<TData, bool>> SoftDeleteFilter<TData>()
        where TData : class, ISoftDeletableMemento
        => data => data.DeletedAt == null;
}
