namespace YAF.Http.RateLimiting;

/// <summary>
/// Holds the counters of the rate limits (<c>08</c> §6) and decides whether a request may pass. The default keeps them in memory, per
/// instance; an app whose instances should share one limit registers its own store in the container, which replaces the default.
/// </summary>
/// <remarks>
/// The limiter asks once per request and limit: once for the global limit, by principal or client address, and once more for an endpoint
/// that asks for <see cref="YafRateLimitPolicies.PerTenant"/>. A store that throws fails the request with <c>500</c>; it is never treated as
/// a permit.
/// </remarks>
public interface IRateLimitStore
{
    /// <summary>
    /// Takes one permit from a partition's bucket, which holds <paramref name="permitsPerMinute"/> permits and gets them back one at a
    /// time, evenly over the minute.
    /// </summary>
    /// <param name="partition">
    /// The partition: <c>principal:&lt;kind&gt;:&lt;id&gt;</c>, <c>address:&lt;address&gt;</c> or <c>tenant:&lt;id&gt;</c>, with <c>none</c>
    /// for a missing address or tenant. It does not name the service: a store shared by several services keeps them apart itself.
    /// </param>
    /// <param name="permitsPerMinute">
    /// The current limit of the partition, at least 1. It changes when the section <c>RateLimiting</c> is reloaded; the default store then
    /// starts a new bucket for the partition.
    /// </param>
    /// <param name="cancellationToken">Cancelled when the client goes away.</param>
    /// <returns>Whether the request may pass, and when to try again if not.</returns>
    ValueTask<RateLimitDecision> AcquireAsync(string partition, int permitsPerMinute, CancellationToken cancellationToken);
}
