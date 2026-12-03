using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Application.Authorization;

/// <summary>
/// Where an app keeps its grants: the one extension point that an app must implement. <see cref="IPermissionEvaluator"/> asks it which
/// permissions a principal holds in a tenant. A principal with no grant in a tenant gets an empty set; a source that cannot answer
/// throws, and the check denies.
/// </summary>
public interface IPrivilegeSource
{
    /// <summary>Gets the permissions that <paramref name="principal"/> holds in <paramref name="tenant"/>.</summary>
    /// <param name="principal">The principal whose grants are looked up.</param>
    /// <param name="tenant">The tenant in which the grants apply.</param>
    /// <param name="ct">A token that cancels the lookup.</param>
    /// <returns>The permissions granted; empty when the principal holds none in the tenant.</returns>
    ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct);
}
