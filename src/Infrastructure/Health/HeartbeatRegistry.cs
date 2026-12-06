using System.Collections.Concurrent;

namespace YAF.Infrastructure.Health;

internal sealed class HeartbeatRegistry(TimeProvider timeProvider) : IHeartbeatRegistry
{
    private readonly ConcurrentDictionary<string, Heartbeat> _heartbeats = new(StringComparer.Ordinal);

    public Heartbeat Register(string name, TimeSpan interval)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        var heartbeat = new Heartbeat(interval, timeProvider);
        return _heartbeats.TryAdd(name, heartbeat)
            ? heartbeat
            : throw new InvalidOperationException($"A heartbeat named '{name}' is already registered.");
    }

    internal bool AnyStalled() => _heartbeats.Values.Any(heartbeat => heartbeat.IsStalled());
}
