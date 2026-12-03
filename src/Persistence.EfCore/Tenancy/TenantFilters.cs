using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Tenancy;

/// <summary>
/// Adds the named query filters of <c>05</c> §2 and §4: <c>tenant</c> to every tenant-owned entity type, which keeps the rows of the
/// context's tenant and of its additional tenants, or every row inside a cross-tenant elevation; and <c>softDelete</c> to every soft-deletable
/// entity type, which keeps the rows that are not deleted. Without a tenant in the context the tenant filter matches no row.
/// </summary>
/// <remarks>
/// The filters name members of the context being configured; EF Core evaluates them against the context that runs the query (research §7).
/// A filter can only be set on the root of a hierarchy, so derived and owned entity types get none of their own.
/// </remarks>
internal static class TenantFilters
{
    /// <summary>The name of the filter on the tenant.</summary>
    public const string Tenant = "tenant";

    /// <summary>The name of the filter on the deleted stamp.</summary>
    public const string SoftDelete = "softDelete";

    private static readonly MethodInfo s_tenantFilter =
        typeof(TenantFilters).GetMethod(nameof(TenantFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_softDeleteFilter =
        typeof(TenantFilters).GetMethod(nameof(SoftDeleteFilter), BindingFlags.NonPublic | BindingFlags.Static)!;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(type => type.BaseType is null && !type.IsOwned()).ToList())
        {
            var clrType = entityType.ClrType;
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

    private static Expression<Func<TData, bool>> SoftDeleteFilter<TData>()
        where TData : class, ISoftDeletableMemento
        => data => data.DeletedAt == null;
}
