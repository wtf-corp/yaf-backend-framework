using System.ComponentModel.DataAnnotations;

namespace YAF.Http.RateLimiting;

/// <summary>
/// One limit of <see cref="RateLimitingOptions"/>: how many requests a partition, such as one principal or one client address, may make per
/// minute. A partition is a token bucket that holds that many permits and gets them back one at a time, evenly over the minute.
/// </summary>
public sealed class RateLimitRule
{
    /// <summary>
    /// Gets or sets how many requests, or for <see cref="RateLimitingOptions.FailedCredentials"/> how many refused credentials, a partition
    /// may have per minute (key <c>&lt;section&gt;:PermitsPerMinute</c>), from 1 to 1 000 000. A request over the limit is answered with
    /// <c>429</c>, a <c>Retry-After</c> header and <see cref="HttpErrors.RateLimited"/>, or <see cref="HttpErrors.CredentialsThrottled"/> for
    /// <see cref="RateLimitingOptions.FailedCredentials"/>. <see langword="null"/> only where the rule may be off, as
    /// <see cref="RateLimitingOptions.PerTenant"/>; anything outside the range fails startup.
    /// </summary>
    [Range(1, 1_000_000)]
    public int? PermitsPerMinute { get; set; }
}
