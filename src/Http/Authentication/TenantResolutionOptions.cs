using System.ComponentModel.DataAnnotations;

namespace YAF.Http.Authentication;

/// <summary>
/// How the tenant of a request is found (<c>08</c> §3). Bound from the section <c>TenantResolution</c> and validated when the host starts.
/// </summary>
/// <remarks>
/// A tenant id that is not a UUID is refused with <see cref="HttpErrors.MalformedTenant"/>. A route value or query parameter named
/// <see cref="RouteParameter"/> must equal the tenant found, unless the endpoint carries
/// <see cref="Authorization.CrossTenantAttribute"/>; otherwise the request is refused with <see cref="HttpErrors.TenantMismatch"/>. An
/// authenticated caller must hold at least one grant in the tenant. The tenant of an anonymous caller is taken as given and grants
/// nothing.
/// </remarks>
public sealed class TenantResolutionOptions
{
    /// <summary>Gets or sets where the tenant is read from (key <c>TenantResolution:Source</c>). The default is <see cref="TenantSource.Header"/>.</summary>
    [EnumDataType(typeof(TenantSource))]
    public TenantSource Source { get; set; } = TenantSource.Header;

    /// <summary>Gets or sets the header that holds the tenant id (key <c>TenantResolution:Header</c>). The default is <c>X-Tenant-Id</c>.</summary>
    public string Header { get; set; } = "X-Tenant-Id";

    /// <summary>
    /// Gets or sets the name of the route value and of the query parameter that hold a tenant id (key
    /// <c>TenantResolution:RouteParameter</c>). The default is <c>tenantId</c>.
    /// </summary>
    public string RouteParameter { get; set; } = "tenantId";
}
