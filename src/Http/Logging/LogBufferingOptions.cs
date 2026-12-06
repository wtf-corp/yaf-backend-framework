using System.ComponentModel.DataAnnotations;

namespace YAF.Http.Logging;

/// <summary>
/// The per-request buffering of log records, bound from the section <c>Telemetry:LogBuffering</c> by
/// <see cref="YafHttpLoggingExtensions.AddYafHttpLogging"/> (<c>12</c> §2 rule 8).
/// </summary>
public sealed class LogBufferingOptions
{
    /// <summary>
    /// Gets or sets whether the <c>Debug</c> and <c>Trace</c> records a request writes are held back (key <c>Telemetry:LogBuffering:Enabled</c>):
    /// written, with the values of the request's execution context, when the request ends with a status of 500 or above, whatever caused it,
    /// and dropped when it ends otherwise. <c>Information</c> and above are written as usual. The default is <see langword="false"/>: nothing is
    /// held back.
    /// </summary>
    [Required]
    public bool Enabled { get; set; }
}
