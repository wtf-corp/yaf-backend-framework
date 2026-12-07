using System.ComponentModel.DataAnnotations;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// The settings of the audit trail, from the section <c>Audit</c> (<c>10</c> §2). Registered for a context that implements
/// <see cref="IAuditDbContext"/>.
/// </summary>
public sealed class AuditOptions
{
    /// <summary>
    /// Gets or sets how old the oldest unsealed audit row may be (key <c>Audit:SealLagThreshold</c>, a time span such as <c>00:01:00</c>).
    /// Beyond it readiness is degraded and the security event <c>audit.seal_lag</c> is recorded. The default is 1 minute; a value that is not
    /// a positive time span of at most 49.17:02:47 fails startup.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan SealLagThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets or sets how long the sealer waits between two runs (key <c>Audit:SealInterval</c>). The default is 5 seconds; a value that is not a
    /// positive time span of at most 49.17:02:47 fails startup.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan SealInterval { get; set; } = TimeSpan.FromSeconds(5);
}
