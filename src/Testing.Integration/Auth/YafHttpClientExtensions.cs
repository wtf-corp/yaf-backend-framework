using System.Net.Http.Headers;
using YAF.Core.Ids;

namespace YAF.Testing.Integration.Auth;

/// <summary>Makes the requests of a test client those of a user of the test host (<c>15</c> §3.2).</summary>
public static class YafHttpClientExtensions
{
    private const string TenantHeader = "X-Tenant-Id";

    /// <summary>
    /// Makes every later request of <paramref name="client"/> carry a bearer token of <paramref name="user"/>, signed by the test issuer of
    /// <see cref="TestAuth"/>, and name <paramref name="tenant"/> in the header <c>X-Tenant-Id</c>. A later call replaces both.
    /// </summary>
    /// <remarks>
    /// The host derives the caller from the token as it does in production; its permissions in the tenant are those granted with
    /// <see cref="TestAuthUser.With(YAF.Application.Authorization.Permission[])"/>. The token is valid for an hour. The header is the
    /// default of <c>TenantResolution:Header</c>.
    /// </remarks>
    /// <param name="client">A client of the factory.</param>
    /// <param name="user">The user the requests come from.</param>
    /// <param name="tenant">The tenant the requests work in.</param>
    /// <param name="authenticationMethods">The methods the user authenticated with, written to the token's <c>amr</c> claim; none by default.</param>
    /// <returns><paramref name="client"/>, to send the request.</returns>
    public static HttpClient As(this HttpClient client, UserId user, TenantId tenant, params string[] authenticationMethods)
    {
        As(client, user, authenticationMethods);
        client.DefaultRequestHeaders.Remove(TenantHeader);
        client.DefaultRequestHeaders.Add(TenantHeader, tenant.ToString());
        return client;
    }

    /// <summary>
    /// Makes every later request of <paramref name="client"/> carry a bearer token of <paramref name="user"/>, signed by the test issuer of
    /// <see cref="TestAuth"/>, without naming a tenant. A later call replaces the token; a tenant header set before is removed.
    /// </summary>
    /// <param name="client">A client of the factory.</param>
    /// <param name="user">The user the requests come from.</param>
    /// <returns><paramref name="client"/>, to send the request.</returns>
    public static HttpClient As(this HttpClient client, UserId user)
    {
        As(client, user, []);
        client.DefaultRequestHeaders.Remove(TenantHeader);
        return client;
    }

    private static void As(HttpClient client, UserId user, string[] authenticationMethods)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(authenticationMethods);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestIssuer.CreateToken(user, authenticationMethods));
    }
}
