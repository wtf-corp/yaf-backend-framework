using System.ComponentModel.DataAnnotations;

namespace YAF.Application.Authorization;

/// <summary>
/// The bounds of the cache from which <see cref="IPermissionEvaluator"/> answers ordinary permissions, read from the keys under
/// <c>Authorization:PrivilegeCache</c>. A privileged permission is never answered from it.
/// </summary>
public sealed class PrivilegeCacheOptions
{
    /// <summary>
    /// Gets or sets how long the grants of a principal in a tenant are used without asking the <see cref="IPrivilegeSource"/> again (key
    /// <c>Authorization:PrivilegeCache:Lifetime</c>, a time span such as <c>00:01:00</c>). The default is 60 seconds; a value that is not a
    /// positive time span fails startup.
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Gets or sets how long after <see cref="Lifetime"/> cached grants still answer while the <see cref="IPrivilegeSource"/> fails (key
    /// <c>Authorization:PrivilegeCache:StaleOnError</c>). Beyond it a failed lookup denies. The default is 30 seconds; a value that is not
    /// a time span of zero or more fails startup.
    /// </summary>
    public TimeSpan StaleOnError { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets how many principal and tenant pairs the cache holds (key <c>Authorization:PrivilegeCache:MaxEntries</c>). When it is
    /// full, the oldest entry goes. The default is 10 000; a value that is not a whole number of at least 1 fails startup.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxEntries { get; set; } = 10_000;
}
