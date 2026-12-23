using System.Threading.RateLimiting;

namespace YAF.Http.RateLimiting;

// 08 §6: the default store, in memory and per instance. It wraps the platform's token buckets (System.Threading.RateLimiting 11.0.1), one
// per partition and limit, so that a limit changed by a reload starts a new bucket. The partitioned limiter refills them and drops them when
// they have been full and idle for a while.
internal sealed class InMemoryRateLimitStore : IRateLimitStore, IDisposable
{
    private readonly PartitionedRateLimiter<Bucket> _buckets = PartitionedRateLimiter.Create<Bucket, Bucket>(static bucket =>
        RateLimitPartition.GetTokenBucketLimiter(bucket, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = bucket.PermitsPerMinute,
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1) / bucket.PermitsPerMinute,
            QueueLimit = 0,
        }));

    public ValueTask<RateLimitDecision> AcquireAsync(string partition, int permitsPerMinute, CancellationToken cancellationToken)
    {
        using var lease = _buckets.AttemptAcquire(new Bucket(partition, permitsPerMinute));

        // A token bucket's refusal always carries the time until its next permit.
        return ValueTask.FromResult(lease.IsAcquired
            ? RateLimitDecision.Allowed
            : RateLimitDecision.Refused(lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : TimeSpan.Zero));
    }

    public void Dispose() => _buckets.Dispose();

    private readonly record struct Bucket(string Partition, int PermitsPerMinute);
}
