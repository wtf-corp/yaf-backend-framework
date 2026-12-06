using System.ComponentModel.DataAnnotations;

namespace YAF.Application.Configuration;

/// <summary>The security settings of the host, read from the keys under <c>Security</c> (<c>10</c> §2).</summary>
public sealed class SecurityOptions
{
    /// <summary>
    /// Gets the keys of the unsafe options that may be on outside Development (key <c>Security:AcknowledgedUnsafe</c>, a list such as
    /// <c>Security:AcknowledgedUnsafe:0</c> = <c>Persistence:DisableRowLevelSecurity</c>). Each acknowledged switch that is on raises a
    /// <c>config.insecure_flag</c> security event and a warning at startup; a switch that is on and not listed here stops the start outside
    /// Development. Empty by default.
    /// </summary>
    [Required]
    public IList<string> AcknowledgedUnsafe { get; } = [];
}
