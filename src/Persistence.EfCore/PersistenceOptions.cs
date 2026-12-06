using System.ComponentModel.DataAnnotations;

namespace YAF.Persistence.EfCore;

/// <summary>The persistence settings of the host, from the section <c>Persistence</c> (<c>10</c> §2).</summary>
public sealed class PersistenceOptions
{
    /// <summary>
    /// Gets or sets whether the database may serve tenant-owned tables without row-level security (key
    /// <c>Persistence:DisableRowLevelSecurity</c>). <see langword="false"/> by default. When <see langword="true"/>, the migrator reports a
    /// tenant-owned table whose row-level security is not enabled, not forced or without the policy <c>yaf_tenant</c> as a warning instead
    /// of refusing to finish. Nothing else changes: the tenant settings are still sent, existing policies keep filtering and the query
    /// filters stay.
    /// </summary>
    /// <remarks>
    /// An unsafe option (<c>09</c> §9): outside Development the host does not start with it on unless <c>Security:AcknowledgedUnsafe</c>
    /// lists its key, and when it is on, the start logs a warning and records a <c>config.insecure_flag</c> security event.
    /// </remarks>
    [Required]
    public bool DisableRowLevelSecurity { get; set; }
}
