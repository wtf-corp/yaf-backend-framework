using Microsoft.EntityFrameworkCore.Query;

namespace YAF.Persistence.EfCore.Jobs;

// The tenant predicate of yaf_jobs, which EfJobStore and EfJobAdmin share (plan 0032, "What isolates yaf_jobs"; plan 0034, T39). With
// row-level security off it is the one layer left, so it is kept here alone.
internal static class JobRows
{
    // The rows of yaf_jobs the scope may reach: every row inside an elevation, outside one the rows of the context's tenants
    // (tenant_id = ANY(...)), never a row without a tenant.
    public static IQueryable<JobRow> Reachable(YafDbContext db)
    {
        if (db.IsCrossTenant)
        {
            return db.Set<JobRow>();
        }

        var tenants = Tenants(db);
        return db.Set<JobRow>().Where(row => row.Tenant != null && tenants.Contains(row.Tenant.Value));
    }

    // The context's tenants: the current one, if any, and the additional ones.
    public static Guid[] Tenants(YafDbContext db) => db.CurrentTenantId is { } current ? [current, .. db.AdditionalTenantIds] : db.AdditionalTenantIds;

    // Clears a row's claim.
    public static void Unclaim(UpdateSettersBuilder<JobRow> setters)
        => setters.SetProperty(r => r.ClaimedBy, (string?)null).SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null);
}
