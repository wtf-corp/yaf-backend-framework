using Microsoft.Extensions.Options;

namespace YAF.Http.RateLimiting;

/// <summary>
/// The rate limits of a service (<c>08</c> §6). Bound from the section <c>RateLimiting</c> by <see cref="YafHttpBuilder.AddRateLimiting"/>
/// and by <see cref="YafHttpBuilder.AddAuthentication"/>, validated at startup and reloadable: a changed limit applies from the next request, and one that fails validation is rejected and the
/// previous limits stay. Counters are in memory, per instance.
/// </summary>
public sealed class RateLimitingOptions
{
    /// <summary>
    /// Gets the limit of each authenticated caller, user or service, counted by its id (key <c>RateLimiting:PerPrincipal</c>). The default
    /// is 300 requests per minute. A value must be set.
    /// </summary>
    [ValidateObjectMembers]
    public RateLimitRule PerPrincipal { get; } = new() { PermitsPerMinute = 300 };

    /// <summary>
    /// Gets the limit of each anonymous caller, counted by its client address (key <c>RateLimiting:PerAddress</c>). Requests without a
    /// remote address count in one shared partition. The default is 60 requests per minute. A value must be set.
    /// </summary>
    [ValidateObjectMembers]
    public RateLimitRule PerAddress { get; } = new() { PermitsPerMinute = 60 };

    /// <summary>
    /// Gets the limit of each tenant, for the endpoints that ask for <see cref="YafRateLimitPolicies.PerTenant"/> (key
    /// <c>RateLimiting:PerTenant</c>). Not set by default: the policy is off, and an endpoint that asks for it fails startup.
    /// </summary>
    [ValidateObjectMembers]
    public RateLimitRule PerTenant { get; } = new();

    /// <summary>
    /// Gets the limit of refused credentials of each client address (key <c>RateLimiting:FailedCredentials</c>; <c>09</c> §3): every API key
    /// and every bearer token that authentication refuses counts, in a fixed window of one minute from the first. Over the limit, a request
    /// that presents a credential is refused before the credential is checked, with <c>429</c>, a <c>Retry-After</c> header until the
    /// window ends and <see cref="HttpErrors.CredentialsThrottled"/>; a request without one is not counted. Requests without a remote
    /// address count in one shared partition. <see cref="YafHttpBuilder.AddAuthentication"/> installs it, with or without
    /// <see cref="YafHttpBuilder.AddRateLimiting"/>. The default is 5 per minute. A value must be set.
    /// </summary>
    [ValidateObjectMembers]
    public RateLimitRule FailedCredentials { get; } = new() { PermitsPerMinute = 5 };
}
