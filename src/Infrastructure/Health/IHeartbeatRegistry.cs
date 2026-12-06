namespace YAF.Infrastructure.Health;

/// <summary>
/// Registers the heartbeats of hosted loops (<c>07</c> §4). The liveness check (tag <see cref="YafHealthTags.Live"/>) is unhealthy while a
/// registered heartbeat has not beaten for three of its intervals, so a stuck loop restarts the instance. <c>AddYafInfrastructure</c>
/// registers it as a singleton.
/// </summary>
/// <example>
/// <code language="csharp">
/// var heartbeat = registry.Register("catalog.import-loop", TimeSpan.FromSeconds(30));
/// while (!stoppingToken.IsCancellationRequested)
/// {
///     heartbeat.Beat();
///     await ImportNextAsync(stoppingToken);
/// }
/// </code>
/// </example>
public interface IHeartbeatRegistry
{
    /// <summary>Registers a heartbeat for one hosted loop; it counts as beaten at the moment of registration.</summary>
    /// <param name="name">The loop's name, unique in the process. Do not put personal data in it.</param>
    /// <param name="interval">How often the loop beats when it is healthy; greater than zero.</param>
    /// <returns>The heartbeat the loop calls <see cref="Heartbeat.Beat"/> on, once per tick.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or white space.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="interval"/> is zero or negative.</exception>
    /// <exception cref="InvalidOperationException">A heartbeat named <paramref name="name"/> is already registered.</exception>
    Heartbeat Register(string name, TimeSpan interval);
}
