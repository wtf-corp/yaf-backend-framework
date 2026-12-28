using System.Net;
using Xunit;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Http;

// The cases of authentication, tenants and permissions (08 §7 items 1 and 2; 09 §4).
public abstract partial class HttpParity<TEntryPoint, TDbContext>
{
    private const string Unauthenticated = "core.authorization.unauthenticated";
    private const string Forbidden = "core.authorization.forbidden";

    // The body of PermissionProbe, and one the host cannot bind: it is cut off.
    private const string PermissionBody = """{"name":"Parity probe 0201"}""";
    private const string UnboundBody = """{"name":""";

    // The permission PermissionProbe requires, which the member grant does not give.
    private static readonly PermissionGrant s_approve = new("items", "approve");

    /// <summary>A request without a token is <c>401</c> with <c>core.authorization.unauthenticated</c>, and the item is not created.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoTokenIs401() => NoTokenIs401Async();

    private async Task NoTokenIs401Async()
    {
        using var client = _factory.CreateClient();

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0202"}""")
            .ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"POST {HttpParityRoutes.Items} without a token", HttpStatusCode.Unauthorized, HttpParityRoutes.Items, (Unauthenticated, null))
            .ConfigureAwait(false);
    }

    /// <summary>A request that needs a permission in a tenant and names no tenant is refused with <c>403</c>
    /// <c>core.authorization.forbidden</c>, though the caller holds the permission in its tenant, where the same request passes.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoTenantIsRefused() => NoTenantIsRefusedAsync();

    private async Task NoTenantIsRefusedAsync()
    {
        var (user, tenant) = NewUser(s_approve);
        using var client = _factory.CreateClient().As(user);

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.PermissionProbe, PermissionBody).ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"POST {HttpParityRoutes.PermissionProbe} without a tenant", HttpStatusCode.Forbidden, HttpParityRoutes.PermissionProbe,
            (Forbidden, null)).ConfigureAwait(false);
        client.As(user, tenant);
        using var inTenant = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.PermissionProbe, PermissionBody).ConfigureAwait(false);
        await ExpectNoContentAsync(inTenant, $"POST {HttpParityRoutes.PermissionProbe} in the caller's tenant").ConfigureAwait(false);
    }

    /// <summary>An item of another tenant is not there for the caller: its <c>GET</c> is <c>404</c>, as for an id that was never used.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AForeignTenantsItemIs404() => AForeignTenantsItemIs404Async();

    private async Task AForeignTenantsItemIs404Async()
    {
        using var owner = NewCaller();
        var id = await CreateAsync(owner, "Parity item 0203", "Kept in its own tenant.").ConfigureAwait(false);
        using var stranger = NewCaller();

        var path = HttpParityRoutes.ItemOf(id);
        using var response = await SendAsync(stranger, HttpMethod.Get, path).ConfigureAwait(false);

        await ExpectProblemAsync(response, $"GET {path} from another tenant", HttpStatusCode.NotFound, path, ("parity.not_found", null))
            .ConfigureAwait(false);
    }

    /// <summary>A request whose permission the caller does not hold is <c>403</c> with <c>core.authorization.forbidden</c> at the edge,
    /// before its body is bound: a body the host cannot bind is still <c>403</c>, and is <c>400</c> once the caller holds the
    /// permission (<c>08</c> §7 item 2).</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AMissingPermissionIs403AtTheEdgeBeforeBinding() => AMissingPermissionIs403AtTheEdgeBeforeBindingAsync();

    private async Task AMissingPermissionIs403AtTheEdgeBeforeBindingAsync()
    {
        using var client = NewCaller();
        var request = $"POST {HttpParityRoutes.PermissionProbe} with {UnboundBody}";

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.PermissionProbe, UnboundBody).ConfigureAwait(false);

        await ExpectProblemAsync(response, $"{request} without the permission", HttpStatusCode.Forbidden, HttpParityRoutes.PermissionProbe, (Forbidden, null))
            .ConfigureAwait(false);
        var (user, tenant) = NewUser(s_approve);
        client.As(user, tenant);
        using var allowed = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.PermissionProbe, UnboundBody).ConfigureAwait(false);
        await ExpectProblemAsync(allowed, $"{request} with the permission", HttpStatusCode.BadRequest, HttpParityRoutes.PermissionProbe, (Malformed, null))
            .ConfigureAwait(false);
    }

    /// <summary>A request marked <see cref="AllowAnonymousRequestAttribute"/> passes without a token: <c>GET</c> of
    /// <see cref="HttpParityRoutes.AnonymousProbe"/> is <c>204</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AnAnonymousRequestPassesWithoutAToken() => AnAnonymousRequestPassesWithoutATokenAsync();

    private async Task AnAnonymousRequestPassesWithoutATokenAsync()
    {
        using var client = _factory.CreateClient();

        using var response = await SendAsync(client, HttpMethod.Get, HttpParityRoutes.AnonymousProbe).ConfigureAwait(false);

        await ExpectNoContentAsync(response, $"GET {HttpParityRoutes.AnonymousProbe} without a token").ConfigureAwait(false);
    }

    // A new user in a new tenant with the member grant and the given ones there.
    private (UserId User, TenantId Tenant) NewUser(params PermissionGrant[] grants)
    {
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, tenant, [s_member, .. grants]);
        return (user, tenant);
    }
}
