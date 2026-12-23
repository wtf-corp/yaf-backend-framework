namespace YAF.Http.RateLimiting;

/// <summary>
/// The answer of an <see cref="IRateLimitStore"/>: the request passes, or it is refused with <c>429</c>, a <c>Retry-After</c> header and
/// <see cref="HttpErrors.RateLimited"/>.
/// </summary>
public sealed class RateLimitDecision
{
    private RateLimitDecision(TimeSpan? retryAfter) => RetryAfter = retryAfter;

    /// <summary>Gets the decision that lets the request pass.</summary>
    public static RateLimitDecision Allowed { get; } = new(null);

    /// <summary>Gets a value indicating whether the request may pass.</summary>
    public bool IsAllowed => RetryAfter is null;

    /// <summary>
    /// Gets how long the client should wait before it tries again, sent as <c>Retry-After</c> in whole seconds, rounded up;
    /// <see langword="null"/> when the request may pass.
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Refuses the request.</summary>
    /// <param name="retryAfter">How long the client should wait before it tries again; zero or more.</param>
    /// <returns>The refusal.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="retryAfter"/> is negative.</exception>
    public static RateLimitDecision Refused(TimeSpan retryAfter)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryAfter, TimeSpan.Zero);
        return new(retryAfter);
    }
}
