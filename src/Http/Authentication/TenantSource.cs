namespace YAF.Http.Authentication;

/// <summary>Where the tenant of a request is read from (<see cref="TenantResolutionOptions.Source"/>).</summary>
public enum TenantSource
{
    /// <summary>The header that <see cref="TenantResolutionOptions.Header"/> names, <c>X-Tenant-Id</c> by default.</summary>
    Header,

    /// <summary>The route value that <see cref="TenantResolutionOptions.RouteParameter"/> names, as in <c>/tenants/{tenantId}/…</c>.</summary>
    RouteSegment,

    /// <summary>The claim of the caller's token that <see cref="JwtClaimOptions.Tenant"/> names. An anonymous caller has none.</summary>
    Claim,
}
