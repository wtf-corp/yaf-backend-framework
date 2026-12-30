using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.Cors;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The transport security suite (<c>15</c> §5; <c>08</c> §6): every endpoint of the factory's app, found from its routes, sends the
/// security headers; a CORS preflight from an origin the app does not list gets no CORS header; no forwarded header is trusted when
/// the app names no proxy; and outside Development every HTTPS response carries HSTS.
/// </summary>
/// <remarks>
/// The endpoints are the app's route endpoints, one entry per HTTP method, <c>GET</c> for one that names none. Each route value gets a fixed
/// id, <c>1</c> where its constraint is <c>int</c> or <c>long</c>, and the tenant in the route value <c>TenantResolution:RouteParameter</c>.
/// <para>
/// The headers are sent by a user who holds, in a tenant of their own, every permission the app's endpoints need, so that a request reaches
/// its endpoint: each response carries <c>X-Content-Type-Options: nosniff</c>, the configured <c>Content-Security-Policy</c>,
/// <c>Referrer-Policy</c> and <c>Permissions-Policy</c>, and <c>Cache-Control: no-store</c>, or <c>private, no-cache</c> with an
/// <c>ETag</c>, whatever its status. A request without a body goes to an endpoint that reads one, and is refused with the headers too. The
/// <c>Server</c> header is Kestrel's, which the in-memory server does not run, so it is not checked here.
/// </para>
/// <para>
/// The preflight comes from <c>https://unlisted.example</c>, which the app must not list in <c>Cors:AllowedOrigins</c>, and asks for each
/// endpoint's method: no <c>Access-Control-*</c> header may come back, so that a browser refuses the call. An app without
/// <see cref="YafHttpBuilder.AddCors"/> passes as well: it answers no preflight.
/// </para>
/// <para>
/// The forwarded headers are sent with each endpoint's method to its address over HTTP, from <c>127.0.0.1</c>, the sender the platform's
/// own forwarded headers trust: with <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto: https</c> the request keeps its scheme and its
/// address. A host that lists a proxy in <c>Http:TrustedProxies</c> or <c>Http:TrustedNetworks</c> that covers <c>127.0.0.1</c> fails.
/// </para>
/// <para>
/// HSTS is checked in a host of its own, built with <see cref="WebApplicationFactory{TEntryPoint}.WithWebHostBuilder"/> in the
/// <c>Staging</c> environment, with <c>Redaction:Hmac:KeyId</c> and a <c>Redaction:Hmac:Key</c> of 32 random bytes generated for it. Each
/// endpoint's method is sent to <c>https://api.example.test/</c>, since the platform's HSTS skips <c>localhost</c>: every response must
/// carry <c>Strict-Transport-Security: max-age=31536000; includeSubDomains</c>. The app's other checks outside Development must pass with
/// the factory's settings; the factory's database serves TLS, as they require.
/// </para>
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogTransportSecurity(CatalogApiHost host) : TransportSecurity&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;;
/// </code>
/// </example>
public abstract class TransportSecurity<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const string UnlistedOrigin = "https://unlisted.example";
    private const string Host = "api.example.test";
    private const string Hsts = "max-age=31536000; includeSubDomains";
    private const string RouteValue = "00000000-0000-7000-8000-000000000001";

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the requests are sent to.</param>
    protected TransportSecurity(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>Every endpoint's response carries the security headers and the cache header, as the app configures them.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task EveryEndpointSendsTheSecurityHeaders() => EveryEndpointSendsTheSecurityHeadersAsync();

    private async Task EveryEndpointSendsTheSecurityHeadersAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var headers = _factory.Services.GetRequiredService<IOptions<HttpOptions>>().Value.SecurityHeaders;
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, tenant, EndpointList.TenantScoped(_factory.Services)
            .Select(endpoint => new PermissionGrant(endpoint.Permission.Feature, endpoint.Permission.Permission)).Distinct());
        using var client = _factory.CreateClient().As(user, tenant);

        List<string> failures = [];
        foreach (var (method, path) in Requests(_factory.Services, Text(tenant)))
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var cache = response.Headers.ETag is null ? "no-store" : "private, no-cache";
            foreach (var (name, expected) in new[]
            {
                ("X-Content-Type-Options", "nosniff"),
                ("Content-Security-Policy", headers.ContentSecurityPolicy),
                ("Referrer-Policy", headers.ReferrerPolicy),
                ("Permissions-Policy", headers.PermissionsPolicy),
                ("Cache-Control", cache),
            })
            {
                var actual = Header(response, name);
                if (actual != expected)
                {
                    failures.Add($"{method} {path} ({(int)response.StatusCode}): expected {name}: {expected}, got {actual ?? "none"}.");
                }
            }
        }

        Report(failures);
    }

    /// <summary>A preflight from an origin the app does not list gets no <c>Access-Control-*</c> header, for every endpoint.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task APreflightFromAnUnlistedOriginIsRefused() => APreflightFromAnUnlistedOriginIsRefusedAsync();

    private async Task APreflightFromAnUnlistedOriginIsRefusedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        if (_factory.Services.GetRequiredService<IOptions<YafCorsOptions>>().Value.AllowedOrigins.Contains(UnlistedOrigin))
        {
            throw new YafAssertionException($"Cors:AllowedOrigins lists {UnlistedOrigin}, the origin the suite needs unlisted.");
        }

        using var client = _factory.CreateClient();
        List<string> failures = [];
        foreach (var (method, path) in Requests(_factory.Services, RouteValue))
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, new Uri(path, UriKind.Relative));
            request.Headers.Add("Origin", UnlistedOrigin);
            request.Headers.Add("Access-Control-Request-Method", method);
            request.Headers.Add("Access-Control-Request-Headers", "content-type");
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var cors = string.Join("; ", response.Headers.NonValidated
                .Where(header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                .Select(header => $"{header.Key}: {header.Value}"));
            if (cors.Length > 0)
            {
                failures.Add($"OPTIONS {path} for {method} from {UnlistedOrigin}: expected no CORS header, got {cors}.");
            }
        }

        Report(failures);
    }

    /// <summary>An HTTP request from <c>127.0.0.1</c> to every endpoint with <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto: https</c>
    /// keeps its address and scheme: neither header is trusted.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoForwardedHeaderIsTrustedByDefault() => NoForwardedHeaderIsTrustedByDefaultAsync();

    private async Task NoForwardedHeaderIsTrustedByDefaultAsync()
    {
        var ct = TestContext.Current.CancellationToken;

        List<string> failures = [];
        foreach (var (method, path) in Requests(_factory.Services, RouteValue))
        {
            var context = await _factory.Server.SendAsync(
                    context =>
                    {
                        var address = new Uri(new Uri($"http://{Host}"), path);
                        context.Request.Method = method;
                        context.Request.Scheme = Uri.UriSchemeHttp;
                        context.Request.Host = new HostString(Host);
                        context.Request.Path = address.AbsolutePath;
                        context.Request.QueryString = new QueryString(address.Query);
                        context.Request.Headers["X-Forwarded-For"] = "203.0.113.7";
                        context.Request.Headers["X-Forwarded-Proto"] = Uri.UriSchemeHttps;
                        context.Connection.RemoteIpAddress = IPAddress.Loopback;
                    },
                    ct)
                .ConfigureAwait(false);
            if (context.Request.Scheme != Uri.UriSchemeHttp || !IPAddress.Loopback.Equals(context.Connection.RemoteIpAddress))
            {
                failures.Add(
                    $"{method} http://{Host}{path} from 127.0.0.1 with X-Forwarded-For and X-Forwarded-Proto: expected scheme http and address " +
                    $"127.0.0.1, got scheme {context.Request.Scheme} and address {context.Connection.RemoteIpAddress}.");
            }
        }

        Report(failures);
    }

    /// <summary>Outside Development, every endpoint's HTTPS response carries <c>Strict-Transport-Security</c> of one year with subdomains.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task HstsOutsideDevelopment() => HstsOutsideDevelopmentAsync();

    private async Task HstsOutsideDevelopmentAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = _factory.WithWebHostBuilder(builder => builder
            .UseEnvironment("Staging")
            .ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                KeyValuePair.Create<string, string?>("Redaction:Hmac:KeyId", "1"),
                KeyValuePair.Create<string, string?>("Redaction:Hmac:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            ])));
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"https://{Host}/") });

        List<string> failures = [];
        foreach (var (method, path) in Requests(host.Services, RouteValue))
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var actual = Header(response, "Strict-Transport-Security");
            if (actual != Hsts)
            {
                failures.Add($"{method} https://{Host}{path} ({(int)response.StatusCode}): expected Strict-Transport-Security: {Hsts}, got {actual ?? "none"}.");
            }
        }

        Report(failures);
    }

    // One request per route endpoint of the app and HTTP method, GET for an endpoint that names none: the method and the path and query,
    // with the tenant in the tenant route value and a fixed id in each other one.
    private static List<(string Method, string Path)> Requests(IServiceProvider services, string tenant)
    {
        var parameter = services.GetRequiredService<IOptions<TenantResolutionOptions>>().Value.RouteParameter;
        var binders = services.GetRequiredService<TemplateBinderFactory>();
        List<(string Method, string Path)> requests =
        [
            .. services.GetRequiredService<EndpointDataSource>().Endpoints
                .OfType<RouteEndpoint>()
                .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                    .Select(method => (method, Address(binders, endpoint.RoutePattern, parameter, tenant)))),
        ];
        return requests.Count > 0 ? requests : throw new YafAssertionException("The app has no route endpoint.");
    }

    private static string Address(TemplateBinderFactory binders, RoutePattern route, string tenantParameter, string tenant)
    {
        var values = new RouteValueDictionary();
        foreach (var parameter in route.Parameters)
        {
            values[parameter.Name] = parameter.Name == tenantParameter ? tenant
                : parameter.ParameterPolicies.Any(policy => policy.Content is "int" or "long") ? "1"
                : RouteValue;
        }

        return binders.Create(route).BindValues(values)
            ?? throw new InvalidOperationException($"No address could be made for the route '{route.RawText}'.");
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.NonValidated.TryGetValues(name, out var values) ? values.ToString() : null;

    private static string Text(TenantId tenant) => tenant.Value.ToString("D", CultureInfo.InvariantCulture);

    private static void Report(List<string> failures)
    {
        if (failures.Count > 0)
        {
            throw new YafAssertionException(string.Join('\n', failures));
        }
    }
}
