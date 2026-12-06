namespace YAF.Infrastructure.Telemetry;

/// <summary>The trace-based sampling of log records, section <c>Telemetry:Sampling</c> of <see cref="TelemetryOptions"/> (<c>12</c> §2 rule 8).</summary>
public sealed class LogSamplingOptions
{
    /// <summary>
    /// Gets or sets whether a log record at <c>Information</c> or below, written inside a trace that is not sampled, is dropped (key
    /// <c>Telemetry:Sampling:Enabled</c>), so that the logs follow the sampling decision of the traces. A record written outside any trace, or
    /// inside a sampled one, is kept. <c>Warning</c> and above are never dropped. The default is <see langword="false"/>: every record is kept.
    /// </summary>
    public bool Enabled { get; set; }
}
