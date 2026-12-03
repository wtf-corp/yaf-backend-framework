using YAF.Core.Ids;
using YAF.Http.Authentication;

namespace YAF.Testing.Integration.Auth;

/// <summary>
/// The identity of the test host (<c>15</c> §3.2; ADR-0015): a test issuer whose tokens the host validates through the same JWT bearer path
/// as production, and the grants of its users, set in code. Get it from the factory's <c>Auth</c>; attach a token with
/// <see cref="YafHttpClientExtensions.As(HttpClient, UserId, TenantId, string[])"/>.
/// </summary>
/// <remarks>
/// The factory sets <c>Auth:Jwt:Authority</c> to <see cref="Issuer"/> and <c>Auth:Jwt:Audiences:0</c> to <see cref="Audience"/>, serves the
/// issuer's metadata to the bearer handler in process, and registers <see cref="Privileges"/> as the app's privilege source. The issuer's
/// signing key is an ECDSA P-256 key generated once per process and never written anywhere. There is no test scheme that bypasses
/// validation and no switch that accepts unsigned tokens.
/// </remarks>
/// <example>
/// <code>
/// var tenant = factory.NewTenant();
/// factory.Auth.User(alice).InTenant(tenant).With(Capabilities.Sessions.All);
///
/// using var client = factory.CreateClient().As(alice, tenant);
/// var response = await client.PostAsync("/api/v1/sessions", content);
/// </code>
/// </example>
public sealed class TestAuth
{
    internal TestAuth()
    {
    }

    /// <summary>Gets the issuer of the test tokens, which is also the authority whose metadata the host reads.</summary>
    public string Issuer { get; } = TestIssuer.Issuer;

    /// <summary>Gets the audience of the test tokens.</summary>
    public string Audience { get; } = TestIssuer.Audience;

    /// <summary>Gets the privilege source of the test host, with the grants made through <see cref="User"/>.</summary>
    public TestPrivilegeSource Privileges { get; } = new();

    internal HttpMessageHandler MetadataHandler { get; } = new TestIssuer.MetadataHandler();

    /// <summary>Gets <paramref name="user"/>, to choose a tenant and grant it permissions there.</summary>
    /// <param name="user">The user; a token for it comes from <c>client.As(user, tenant)</c>.</param>
    /// <returns>The user, in no tenant yet.</returns>
    public TestAuthUser User(UserId user) => new(Privileges, user, tenant: null);

    // User ids are otherwise a hash of issuer and subject, so a test token's subject is made the user id it was created for. A token of any
    // other issuer goes to the app's own resolver, if it registered one.
    internal IUserIdResolver UserIdResolver(IUserIdResolver? appResolver) => new TestUserIdResolver(Issuer, appResolver);

    private sealed class TestUserIdResolver(string issuer, IUserIdResolver? appResolver) : IUserIdResolver
    {
        public ValueTask<UserId?> ResolveAsync(ExternalIdentity identity, CancellationToken ct)
        {
            if (identity.Issuer == issuer && Guid.TryParse(identity.Subject, out var id))
            {
                return ValueTask.FromResult<UserId?>(UserId.From(id));
            }

            return appResolver?.ResolveAsync(identity, ct) ?? ValueTask.FromResult<UserId?>(null);
        }
    }
}
