using Microsoft.Extensions.Configuration;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Authorization;

/// <summary>
/// The Catalog service's privilege source in Development (ADR-0015: a Development-only stand-in): the grants written in the configuration
/// under <c>DevelopmentPrivileges:&lt;user id&gt;:&lt;tenant id&gt;</c>, each as <c>feature.permission</c>, for example
/// <c>"DevelopmentPrivileges": { "&lt;user id&gt;": { "&lt;tenant id&gt;": [ "sessions.view", "sessions.manage" ] } }</c>.
/// </summary>
/// <remarks>
/// A principal that is not a user, or a user with no entry for the tenant, holds nothing. The configuration is read at each lookup, so a
/// changed grant applies once the privilege cache lets it. An app replaces this with its own <see cref="IPrivilegeSource"/>.
/// </remarks>
#region development-privilege-source
internal sealed class DevelopmentPrivilegeSource(IConfiguration configuration) : IPrivilegeSource
{
    private const string Section = "DevelopmentPrivileges";

    public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var granted = new HashSet<PermissionGrant>();
        if (principal.UserId is { } user)
        {
            foreach (var value in configuration.GetSection($"{Section}:{user}:{tenant}").GetChildren().Select(entry => entry.Value))
            {
                var parts = value?.Split('.') ?? [];
                if (parts is not [{ Length: > 0 } feature, { Length: > 0 } permission])
                {
                    throw new InvalidOperationException($"Every grant under {Section} must be written as feature.permission.");
                }

                granted.Add(new PermissionGrant(feature, permission));
            }
        }

        return ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(granted);
    }
}
#endregion
