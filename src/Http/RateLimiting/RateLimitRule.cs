using System.ComponentModel.DataAnnotations;

namespace YAF.Http.RateLimiting;

/// <summary>
/// One limit of <see cref="RateLimitingOptions"/>: how many requests a partition, such as one principal or one client address, may make per
/// minute. A partition is a token bucket that holds that many permits and gets them back one at a time, evenly over the minute.
/// </summary>
public sealed class RateLimitRule
{
    /// <summary>
    /// Gets or sets the requests a partition may make per minute (key <c>&lt;section&gt;:PermitsPerMinute</c>), at least 1. A request over
    /// the limit is answered with <c>429</c>, a <c>Retry-After</c> header and <see cref="HttpErrors.RateLimited"/>. <see langword="null"/>
    /// only where the rule may be off, as <see cref="RateLimitingOptions.PerTenant"/>; anything below 1 fails startup.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int? PermitsPerMinute { get; set; }
}
