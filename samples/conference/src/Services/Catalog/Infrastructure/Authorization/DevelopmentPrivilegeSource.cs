using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Authorization;

/// <summary>
/// The Catalog service's privilege source in Development (ADR-0015: a Development-only stand-in): the grants of
/// <see cref="DevelopmentPrivilegesOptions"/>, written in the configuration under <c>DevelopmentPrivileges:&lt;user id&gt;:&lt;tenant id&gt;</c>, each as <c>feature.permission</c>, for example
/// <c>"DevelopmentPrivileges": { "&lt;user id&gt;": { "&lt;tenant id&gt;": [ "sessions.view", "sessions.manage" ] } }</c>.
/// </summary>
/// <remarks>
/// A principal that is not a user, or a user with no entry for the tenant, holds nothing. The grants are bound once at startup, where a
/// malformed one stops the host. An app replaces this with its own <see cref="IPrivilegeSource"/>.
/// </remarks>
#region development-privilege-source
internal sealed class DevelopmentPrivilegeSource(IOptions<DevelopmentPrivilegesOptions> options) : IPrivilegeSource
{
    public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var granted = new HashSet<PermissionGrant>();
        if (principal.UserId is { } user && options.Value.TryGetValue(user.ToString(), out var tenants))
        {
            // The binder creates the inner dictionaries; configuration keys compare without case, so the tenant does too.
            var grants = tenants.FirstOrDefault(entry => string.Equals(entry.Key, tenant.ToString(), StringComparison.OrdinalIgnoreCase)).Value;
            foreach (var value in grants ?? [])
            {
                granted.Add(DevelopmentPrivilegesOptions.Parse(value) ?? throw new InvalidOperationException(
                    $"Every grant under {DevelopmentPrivilegesOptions.Section} must be written as feature.permission."));
            }
        }

        return ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(granted);
    }
}
#endregion
