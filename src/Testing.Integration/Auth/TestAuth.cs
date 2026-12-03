using YAF.Core.Ids;

namespace YAF.Testing.Integration.Auth;

/// <summary>
/// The identity of the test host (<c>15</c> §3.2; ADR-0015): the grants of its users, set in code. Choose a user with <see cref="User"/>,
/// its tenant with <see cref="TestAuthUser.InTenant"/>, then grant with <see cref="TestAuthUser.With(YAF.Application.Authorization.Permission[])"/>.
/// </summary>
/// <remarks>
/// The grants are those of <see cref="Privileges"/>, a privilege source that answers from them alone. A test never builds one itself.
/// </remarks>
/// <example>
/// <code>
/// var tenant = factory.NewTenant();
/// factory.Auth.User(alice).InTenant(tenant).With(Capabilities.Sessions.All);
/// </code>
/// </example>
public sealed class TestAuth
{
    internal TestAuth()
    {
    }

    /// <summary>Gets the privilege source of the test host, with the grants made through <see cref="User"/>.</summary>
    public TestPrivilegeSource Privileges { get; } = new();

    /// <summary>Gets <paramref name="user"/>, to choose a tenant and grant it permissions there.</summary>
    /// <param name="user">The user whose grants are set.</param>
    /// <returns>The user, in no tenant yet.</returns>
    public TestAuthUser User(UserId user) => new(Privileges, user, tenant: null);
}
