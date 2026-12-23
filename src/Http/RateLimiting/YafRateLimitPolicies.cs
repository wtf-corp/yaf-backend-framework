namespace YAF.Http.RateLimiting;

/// <summary>
/// The names of the rate limit policies <see cref="YafHttpBuilder.AddRateLimiting"/> registers, for an endpoint to ask for with
/// <c>RequireRateLimiting</c> (<c>09</c> §2 API6: named policies for sensitive flows).
/// </summary>
public static class YafRateLimitPolicies
{
    /// <summary>
    /// The policy that limits all requests of one tenant together, by <see cref="RateLimitingOptions.PerTenant"/>, in addition to the
    /// limit per principal or address. Requests without a tenant count in one shared partition. An endpoint that asks for it while
    /// <c>RateLimiting:PerTenant:PermitsPerMinute</c> is not set fails startup.
    /// </summary>
    public const string PerTenant = "yaf.per-tenant";
}
