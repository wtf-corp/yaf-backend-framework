using YAF.Application.Authorization;
using YAF.Core.Ids;

namespace YAF.Testing.Integration.Auth;

/// <summary>
/// A user of the test host whose grants a test sets in code (<c>15</c> §3.2), made by <see cref="TestAuth.User"/>. Choose the tenant with
/// <see cref="InTenant"/>, then grant with <see cref="With(Permission[])"/> and take away with <see cref="Revoke"/>.
/// </summary>
/// <example>
/// <code>
/// factory.Auth.User(alice).InTenant(t1).With(Capabilities.Sessions.All);
/// </code>
/// </example>
public sealed class TestAuthUser
{
    private readonly TestPrivilegeSource _privileges;
    private readonly UserId _user;
    private readonly TenantId? _tenant;

    internal TestAuthUser(TestPrivilegeSource privileges, UserId user, TenantId? tenant)
    {
        _privileges = privileges;
        _user = user;
        _tenant = tenant;
    }

    /// <summary>Gets the same user in <paramref name="tenant"/>: the grants made through the result apply in that tenant only.</summary>
    /// <param name="tenant">The tenant the grants apply in.</param>
    /// <returns>The user in that tenant.</returns>
    public TestAuthUser InTenant(TenantId tenant) => new(_privileges, _user, tenant);

    /// <summary>Grants <paramref name="permissions"/> to the user in the chosen tenant, in addition to what it holds.</summary>
    /// <param name="permissions">Permissions of a capability catalogue, each belonging to a feature.</param>
    /// <returns>This user, to grant or revoke more.</returns>
    /// <exception cref="InvalidOperationException">No tenant was chosen with <see cref="InTenant"/>.</exception>
    /// <exception cref="ArgumentException">A permission belongs to no feature.</exception>
    public TestAuthUser With(params Permission[] permissions) => With((IEnumerable<Permission>)permissions);

    /// <summary>Grants <paramref name="permissions"/> to the user in the chosen tenant, in addition to what it holds; for example all
    /// permissions of a feature, <c>Capabilities.Sessions.All</c>.</summary>
    /// <param name="permissions">Permissions of a capability catalogue, each belonging to a feature.</param>
    /// <returns>This user, to grant or revoke more.</returns>
    /// <exception cref="InvalidOperationException">No tenant was chosen with <see cref="InTenant"/>.</exception>
    /// <exception cref="ArgumentException">A permission belongs to no feature.</exception>
    public TestAuthUser With(IEnumerable<Permission> permissions)
    {
        _privileges.Grant(_user, Tenant(), Grants(permissions));
        return this;
    }

    /// <summary>Takes <paramref name="permissions"/> away from the user in the chosen tenant, as an app revokes them at its source.</summary>
    /// <param name="permissions">Permissions of a capability catalogue, each belonging to a feature; one the user does not hold is ignored.</param>
    /// <returns>This user, to grant or revoke more.</returns>
    /// <exception cref="InvalidOperationException">No tenant was chosen with <see cref="InTenant"/>.</exception>
    /// <exception cref="ArgumentException">A permission belongs to no feature.</exception>
    public TestAuthUser Revoke(params Permission[] permissions)
    {
        _privileges.Revoke(_user, Tenant(), Grants(permissions));
        return this;
    }

    private TenantId Tenant() =>
        _tenant ?? throw new InvalidOperationException("Choose the tenant of the grants with InTenant before With or Revoke.");

    private static List<PermissionGrant> Grants(IEnumerable<Permission> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return [.. permissions.Select(permission => new PermissionGrant(
            permission?.Feature ?? throw new ArgumentException("Every permission must belong to a feature of a capability catalogue.", nameof(permissions)),
            permission.Name))];
    }
}
