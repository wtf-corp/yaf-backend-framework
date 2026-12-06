namespace YAF.Infrastructure.Health;

/// <summary>
/// The heartbeat of one hosted loop, obtained from <see cref="IHeartbeatRegistry.Register"/>. The loop calls <see cref="Beat"/> on each tick;
/// when it has not done so for three intervals, liveness is unhealthy. Safe to call from any thread.
/// </summary>
public sealed class Heartbeat
{
    private readonly TimeProvider _timeProvider;
    private readonly long _stallAfterTicks;
    private long _lastBeatTicks;

    internal Heartbeat(TimeSpan interval, TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _stallAfterTicks = interval.Ticks * 3;
        _lastBeatTicks = timeProvider.GetUtcNow().UtcTicks;
    }

    /// <summary>Records that the loop is alive at the current time.</summary>
    public void Beat() => Interlocked.Exchange(ref _lastBeatTicks, _timeProvider.GetUtcNow().UtcTicks);

    // Stalled once three intervals have passed since the last beat (07 §4).
    internal bool IsStalled() => _timeProvider.GetUtcNow().UtcTicks - Interlocked.Read(ref _lastBeatTicks) >= _stallAfterTicks;
}
