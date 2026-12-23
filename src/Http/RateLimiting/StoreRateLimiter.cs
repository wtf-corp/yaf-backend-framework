using System.Threading.RateLimiting;

namespace YAF.Http.RateLimiting;

// The limiter of one partition, which asks the store (08 §6, IRateLimitStore). It holds no counters, so it is always idle: the partitioned
// limiter may drop it at any time and makes a new one for the next request. Its synchronous attempt answers no without asking, so that the
// rate limiting middleware (ASP.NET Core 11.0.1) goes on to AcquireAsync, and the store is asked once per request.
internal sealed class StoreRateLimiter(IRateLimitStore store, string partition, int permitsPerMinute) : RateLimiter
{
    private static readonly RateLimitLease s_notAsked = new Lease(null);

    private static readonly RateLimitLease s_allowed = new Lease(null) { Acquired = true };

    public override TimeSpan? IdleDuration => TimeSpan.MaxValue;

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => s_notAsked;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        var decision = await store.AcquireAsync(partition, permitsPerMinute, cancellationToken).ConfigureAwait(false);
        return decision.IsAllowed ? s_allowed : new Lease(decision.RetryAfter);
    }

    // A refusal carries the store's Retry-After, which the rejection writes as the header.
    private sealed class Lease(TimeSpan? retryAfter) : RateLimitLease
    {
        public bool Acquired { get; init; }

        public override bool IsAcquired => Acquired;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (metadataName == MetadataName.RetryAfter.Name && retryAfter is { } after)
            {
                metadata = after;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
