namespace YAF.Infrastructure.Health;

/// <summary>
/// The tags YAF puts on its health checks (<c>12</c> §6). The app's service defaults map one endpoint per tag: <c>/health/live</c>,
/// <c>/health/startup</c> and <c>/health/ready</c>, each running only the checks that carry its tag.
/// </summary>
/// <example>
/// <code language="csharp">
/// app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = check => check.Tags.Contains(YafHealthTags.Live) });
/// </code>
/// </example>
public static class YafHealthTags
{
    /// <summary>The liveness tag: the process runs and every registered heartbeat is fresh. No dependency is checked under it.</summary>
    public const string Live = "live";

    /// <summary>The startup tag: the startup checks passed and no migration is pending.</summary>
    public const string Startup = "startup";

    /// <summary>The readiness tag: the required dependencies are reachable and the host is not shutting down.</summary>
    public const string Ready = "ready";
}
