using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Tenancy;

/// <summary>
/// The audited waiver that <c>BannedSymbols.txt</c> and <c>01</c> §2 name for <c>IgnoreQueryFilters</c>: the one place in YAF that ignores a
/// query filter. It ignores only the named filter <c>softDelete</c> (<see cref="TenantFilters.SoftDelete"/>), never the tenant filter, so a
/// query sees the deleted rows of its own tenants only, or of every tenant inside a cross-tenant elevation; row-level security applies as
/// always.
/// </summary>
/// <remarks>
/// Only framework code of <c>YAF.Persistence.EfCore</c> that must reach deleted rows uses it: re-encryption, which rewrites them so that an
/// old key can be removed (<c>05</c> §6). A new caller is a guard change.
/// </remarks>
internal static class SoftDeleteFilter
{
    /// <summary>Returns the query without the <c>softDelete</c> filter; every other filter stays.</summary>
    /// <typeparam name="T">The entity type of the query.</typeparam>
    /// <param name="query">The query.</param>
    /// <returns>The query, including soft-deleted rows.</returns>
    [SuppressMessage(
        "ApiDesign",
        "RS0030",
        Justification = "The audited waiver of BannedSymbols.txt and 01 §2: only the softDelete filter, by name. The owner's decision of 2026-12-08, #1168.")]
    public static IQueryable<T> IncludingSoftDeleted<T>(this IQueryable<T> query)
        where T : class
        => query.IgnoreQueryFilters([TenantFilters.SoftDelete]);
}
