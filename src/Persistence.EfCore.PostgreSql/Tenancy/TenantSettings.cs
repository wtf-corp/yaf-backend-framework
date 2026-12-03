using System.Globalization;
using YAF.Application.Context;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// The values of the two transaction-local settings the policy <c>yaf_tenant</c> reads (05 §4): <c>yaf.tenant_ids</c>, the current tenant
/// and the additional ones, comma-separated, empty without an execution context; and <c>yaf.bypass_rls</c>, <c>on</c> inside a
/// cross-tenant elevation and <c>off</c> otherwise.
/// </summary>
/// <param name="TenantIds">The value of <c>yaf.tenant_ids</c>.</param>
/// <param name="Bypass">The value of <c>yaf.bypass_rls</c>.</param>
internal readonly record struct TenantSettings(string TenantIds, string Bypass)
{
    public static TenantSettings Of(ITenantScope scope)
    {
        var tenants = scope.TenantId is { } tenant ? scope.AdditionalTenants.Prepend(tenant) : scope.AdditionalTenants;
        return new TenantSettings(
            string.Join(',', tenants.Distinct().Select(id => id.Value.ToString("D", CultureInfo.InvariantCulture))),
            scope.IsCrossTenant ? "on" : "off");
    }
}
