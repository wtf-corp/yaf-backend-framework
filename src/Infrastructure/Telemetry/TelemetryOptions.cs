using System.ComponentModel.DataAnnotations;

namespace YAF.Infrastructure.Telemetry;

/// <summary>
/// The telemetry settings of YAF, bound from the section <c>Telemetry</c> by
/// <see cref="YafTelemetryServiceCollectionExtensions.AddYafTelemetry"/> (<c>12</c> §2 rule 8).
/// </summary>
public sealed class TelemetryOptions
{
    /// <summary>Gets the trace-based sampling of log records (section <c>Telemetry:Sampling</c>). It is off by default.</summary>
    [Required]
    public LogSamplingOptions Sampling { get; } = new();
}
