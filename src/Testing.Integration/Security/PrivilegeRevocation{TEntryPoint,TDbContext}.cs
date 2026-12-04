using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The privilege revocation suite (<c>15</c> §5; <c>09</c> §4 item 6, §12): a permission taken away at the privilege source stops being
/// honoured. A privileged permission is refused on the next request, while the user's grants are still cached; an ordinary one once
/// <see cref="PrivilegeCacheOptions.Lifetime"/> has passed on the factory's <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Clock"/>,
/// or at once after <see cref="IPrivilegeCacheInvalidator.Evict"/>.
/// </summary>
/// <remarks>
/// Each test grants both permissions to a new user in a new tenant with <see cref="Auth.TestAuthUser.With(Permission[])"/>, sends its request
/// once, which must pass the check and so warms the cache, revokes that request's permission with <see cref="Auth.TestAuthUser.Revoke"/>, and
/// sends it again. Passing the check is any answer but <c>401</c> and <c>403</c>, so a request for something that does not exist will do; a
/// refusal is <c>403</c>. The user keeps the other permission, so the refusal comes from the revoked one, not from the tenant check.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogPrivilegeRevocation(CatalogApiHost host) : PrivilegeRevocation&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;
/// {
///     protected override Permission PrivilegedPermission => Capabilities.Sessions["publish"];
///     protected override Permission OrdinaryPermission => Capabilities.Sessions["view"];
///     protected override HttpRequestMessage PrivilegedRequest() => new(HttpMethod.Post, new Uri($"/api/v1/sessions/{Guid.CreateVersion7()}/publish", UriKind.Relative));
///     protected override HttpRequestMessage OrdinaryRequest() => new(HttpMethod.Get, new Uri($"/api/v1/sessions/{Guid.CreateVersion7()}", UriKind.Relative));
/// }
/// </code>
/// </example>
public abstract class PrivilegeRevocation<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the requests are sent to.</param>
    protected PrivilegeRevocation(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Gets a privileged permission of the app's capability catalogue, the one <see cref="PrivilegedRequest"/> needs.</summary>
    protected abstract Permission PrivilegedPermission { get; }

    /// <summary>Gets an ordinary permission of the app's capability catalogue, the one <see cref="OrdinaryRequest"/> needs.</summary>
    protected abstract Permission OrdinaryPermission { get; }

    /// <summary>Creates a request that needs <see cref="PrivilegedPermission"/> in the request's tenant; a new one at each call.</summary>
    /// <returns>The request, without a token or a tenant, which the suite adds.</returns>
    protected abstract HttpRequestMessage PrivilegedRequest();

    /// <summary>Creates a request that needs <see cref="OrdinaryPermission"/> in the request's tenant; a new one at each call.</summary>
    /// <returns>The request, without a token or a tenant, which the suite adds.</returns>
    protected abstract HttpRequestMessage OrdinaryRequest();

    /// <summary>A revoked privileged permission is refused on the next request, with the user's grants still cached.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task PrivilegedRevokedIsRefusedOnTheNextRequest() =>
        RevokedIsRefusedAsync(PrivilegedRequest, PrivilegedPermission, "on the next request", _ => { });

    /// <summary>A revoked ordinary permission is refused once the privilege cache's lifetime has passed on the test clock.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task OrdinaryRevokedIsRefusedAfterTheCacheLifetime() =>
        RevokedIsRefusedAsync(OrdinaryRequest, OrdinaryPermission, "after the cache lifetime", _ =>
            _factory.Clock.Advance(_factory.Services.GetRequiredService<IOptions<PrivilegeCacheOptions>>().Value.Lifetime));

    /// <summary>A revoked ordinary permission is refused at once after the app evicts the user's cached grants.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task OrdinaryRevokedIsRefusedAtOnceAfterEvict() =>
        RevokedIsRefusedAsync(OrdinaryRequest, OrdinaryPermission, "at once after Evict", user =>
            _factory.Services.GetRequiredService<IPrivilegeCacheInvalidator>().Evict(user));

    // Grants both permissions, sends the request (which must pass), revokes the request's permission, runs between and sends it again.
    private async Task RevokedIsRefusedAsync(Func<HttpRequestMessage> create, Permission permission, string when, Action<UserId> between)
    {
        var ct = TestContext.Current.CancellationToken;
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        var grants = _factory.Auth.User(user).InTenant(tenant).With(PrivilegedPermission, OrdinaryPermission);
        using var client = _factory.CreateClient().As(user, tenant);

        var granted = await SendAsync(client, create, ct).ConfigureAwait(false);
        if (granted.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new YafAssertionException($"Expected {granted.Request} to pass with {Name(permission)} granted, got {(int)granted.Status}.");
        }

        grants.Revoke(permission);
        between(user);

        var revoked = await SendAsync(client, create, ct).ConfigureAwait(false);
        if (revoked.Status != HttpStatusCode.Forbidden)
        {
            throw new YafAssertionException(
                $"Expected {revoked.Request} to be refused with 403 {when}, {Name(permission)} revoked; got {(int)revoked.Status}.");
        }
    }

    private static async Task<(string Request, HttpStatusCode Status)> SendAsync(
        HttpClient client, Func<HttpRequestMessage> create, CancellationToken ct)
    {
        using var request = create();
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        return ($"{request.Method} {request.RequestUri}", response.StatusCode);
    }

    private static string Name(Permission permission) => $"{permission.Feature}.{permission.Name}";
}
