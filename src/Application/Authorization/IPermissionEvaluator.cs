using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Application.Authorization;

/// <summary>
/// Answers whether a principal holds a permission in a tenant, from the app's <see cref="IPrivilegeSource"/>. Answers may come from a
/// short-lived cache, except for a permission declared privileged, which is always asked of the source. A lookup that fails denies.
/// </summary>
public interface IPermissionEvaluator
{
    /// <summary>Answers whether <paramref name="principal"/> holds the permission in <paramref name="tenant"/>.</summary>
    /// <param name="principal">The principal whose permission is checked.</param>
    /// <param name="tenant">The tenant in which the permission must be held.</param>
    /// <param name="feature">The name of the feature.</param>
    /// <param name="permission">The name of the permission within the feature.</param>
    /// <param name="ct">A token that cancels the check.</param>
    /// <returns><see langword="true"/> when the principal holds the permission; otherwise <see langword="false"/>.</returns>
    ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct);

    /// <summary>Answers whether <paramref name="principal"/> holds at least one permission in <paramref name="tenant"/>.</summary>
    /// <param name="principal">The principal whose grants are checked.</param>
    /// <param name="tenant">The tenant in which a grant must be held.</param>
    /// <param name="ct">A token that cancels the check.</param>
    /// <returns><see langword="true"/> when the principal holds any permission in the tenant; otherwise <see langword="false"/>.</returns>
    ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct);
}
