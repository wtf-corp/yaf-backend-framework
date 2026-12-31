using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Http.Tests.Authentication;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authorization;
using YAF.Http.Logging;
using YAF.Http.Pipeline;

namespace Http.Tests;

public sealed class UseYafHttpTests
{
    [Fact]
    public async Task UseYafHttp_ReturnsTheSameBuilder()
    {
        // UseYafHttp needs authentication and a privilege source (09 §3): the in-process issuer's settings and a source that grants nothing.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        await using var app = builder.Build();

        var returned = app.UseYafHttp();

        returned.Should().BeSameAs(app);
    }

    [Fact]
    public async Task Order_IsTheDocumentedOne()
    {
        // 08 §1, with every optional piece built so far: HTTP logging, CORS and rate limiting.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }),
            static builder =>
            {
                builder.AddYafHttpLogging();
                builder.AddYafHttp(static http => http.AddCors().AddRateLimiting());
            });
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            host.Services.GetRequiredService<PipelineRecord>().Pieces.Should().Equal(
                "HttpLogging",
                "ForwardedHeaders",
                "ExceptionHandler",
                "LogBufferFlush",
                "TransportSecurity",
                "SecurityHeaders",
                "TraceResponse",
                "RequestTimeouts",
                "RequestLimits",
                "Cors",
                "Authentication",
                "ExecutionContext",
                "RateLimiter",
                "Authorization",
                "IfMatchRequired",
                "IdempotencyKeyCheck",
                "ListQueryCheck");
        }
    }

    [Fact]
    public async Task ForwardedHeaders_ComeBeforeAuthentication()
    {
        // The transformation runs inside authentication, for a caller with a valid token, and sees the address the trusted proxy forwarded.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }).AddHttpContextAccessor()
                .AddSingleton<IClaimsTransformation>(static provider => new SeenAddress(provider.GetRequiredService<IHttpContextAccessor>())),
            static builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Http:TrustedProxies:0"] = "127.0.0.1" }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/declares-nothing", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Issuer!.CreateToken());
            request.Headers.Add("X-Forwarded-For", "203.0.113.7");

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            ((SeenAddress)host.Services.GetRequiredService<IClaimsTransformation>()).Address.Should().Be("203.0.113.7");
        }
    }

    [Fact]
    public async Task SecurityHeaders_ComeBeforeAuthentication()
    {
        // The endpoint declares nothing, so an anonymous caller is challenged by authorization; the headers enclose that step too.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            using var response = await host.Client.GetAsync(
                new Uri("/declares-nothing", UriKind.Relative), TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            response.Headers.GetValues("Content-Security-Policy").Should().Equal("default-src 'none'; frame-ancestors 'none'");
            response.Headers.GetValues("Cache-Control").Should().Equal("no-store");
        }
    }

    [Fact]
    public async Task HttpsRedirect_ComesAfterForwardedHeadersAndBeforeAuthentication()
    {
        // The endpoint declares nothing: an anonymous HTTP request is redirected before authorization challenges it, and one the trusted
        // proxy forwards as HTTPS is not redirected and reaches that challenge.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }),
            static builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Http:TrustedProxies:0"] = "127.0.0.1",
                ["HTTPS_PORT"] = "8443",
            }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { BaseAddress = host.Client.BaseAddress };
            using var forwarded = new HttpRequestMessage(HttpMethod.Get, new Uri("/declares-nothing", UriKind.Relative));
            forwarded.Headers.Add("X-Forwarded-For", "203.0.113.7");
            forwarded.Headers.Add("X-Forwarded-Proto", "https");

            using var plain = await client.GetAsync(new Uri("/declares-nothing", UriKind.Relative), TestContext.Current.CancellationToken);
            using var https = await client.SendAsync(forwarded, TestContext.Current.CancellationToken);

            plain.StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);
            https.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    [Fact]
    public async Task RequestLimits_ComeBeforeAuthentication()
    {
        // The transformation runs inside authentication, for a caller with a valid token, and sees what the limits set on the request.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }).AddHttpContextAccessor()
                .AddSingleton<IClaimsTransformation>(static provider => new SeenLimits(provider.GetRequiredService<IHttpContextAccessor>())));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/declares-nothing", UriKind.Relative));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Issuer!.CreateToken());

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var seen = (SeenLimits)host.Services.GetRequiredService<IClaimsTransformation>();
            seen.Timeout.Should().BeTrue();
            seen.MaxRequestBodySize.Should().Be(1_048_576);
        }
    }

    [Fact]
    public async Task Cors_ComesAfterSecurityHeadersAndBeforeAuthentication()
    {
        // A preflight with a valid token to an endpoint that declares nothing: CORS answers it, with the security headers, and neither
        // authentication's transformation nor authorization sees it.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }).AddSingleton<IClaimsTransformation>(static _ => new Transformed()),
            static builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "https://app.example.test" });
                builder.AddYafHttp(static http => http.AddCors());
            });
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = Preflight("https://app.example.test");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", host.Issuer!.CreateToken());

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.NoContent);
            response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("https://app.example.test");
            response.Headers.GetValues("Content-Security-Policy").Should().Equal("default-src 'none'; frame-ancestors 'none'");
            ((Transformed)host.Services.GetRequiredService<IClaimsTransformation>()).Ran.Should().BeFalse();
        }
    }

    [Fact]
    public async Task WithoutAddCors_APreflightGetsNoCorsHeader()
    {
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }),
            static builder => builder.Configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Cors:AllowedOrigins:0"] = "https://app.example.test" }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();
            using var request = Preflight("https://app.example.test");

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

            response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        }
    }

    [Fact]
    public async Task UseYafHttp_MissingIfMatchWhenAnonymous_Is401()
    {
        // Authorization challenges the caller before the missing header is seen; the next test shows that the same request reaches the check.
        var response = await PutWithoutIfMatchAsync(authenticated: false);

        response.Should().Be((HttpStatusCode.Unauthorized, AuthorizationErrors.Unauthenticated.Code));
    }

    [Fact]
    public async Task UseYafHttp_MissingIfMatchWhenAuthenticated_Is412()
    {
        var response = await PutWithoutIfMatchAsync(authenticated: true);

        response.Should().Be((HttpStatusCode.PreconditionFailed, HttpErrors.IfMatchRequired.Code));
    }

    // Sends a PUT without If-Match to an endpoint that dispatches a user-scoped [RequiresIfMatch] request, and returns the status and the
    // problem's code, or null for a response without a problem.
    private static async Task<(HttpStatusCode Status, string? Code)> PutWithoutIfMatchAsync(bool authenticated)
    {
        var host = new HttpTestHost(
            static app => app.MapPut("/sessions", static () => "never").Dispatches<RenameSessionCommand>(),
            static services => services.AddYafApplication(static _ => { }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync().ConfigureAwait(true);
            using var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/sessions", UriKind.Relative));
            request.Headers.Authorization = authenticated ? new AuthenticationHeaderValue("Bearer", host.Issuer!.CreateToken()) : null;

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(true);
            if (response.Content.Headers.ContentType?.MediaType != "application/problem+json")
            {
                return (response.StatusCode, null);
            }

            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            using var problem = JsonDocument.Parse(text);
            return (response.StatusCode, problem.RootElement.GetProperty("code").GetString());
        }
    }

    private static HttpRequestMessage Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, new Uri("/declares-nothing", UriKind.Relative));
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        return request;
    }

    private sealed class Transformed : IClaimsTransformation
    {
        public bool Ran { get; private set; }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            Ran = true;
            return Task.FromResult(principal);
        }
    }

    private sealed class SeenAddress(IHttpContextAccessor accessor) : IClaimsTransformation
    {
        public string? Address { get; private set; }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            Address = accessor.HttpContext!.Connection.RemoteIpAddress?.ToString();
            return Task.FromResult(principal);
        }
    }

    private sealed class SeenLimits(IHttpContextAccessor accessor) : IClaimsTransformation
    {
        public bool Timeout { get; private set; }

        public long? MaxRequestBodySize { get; private set; }

        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
        {
            var features = accessor.HttpContext!.Features;
            Timeout = features.Get<IHttpRequestTimeoutFeature>() is not null;
            MaxRequestBodySize = features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize;
            return Task.FromResult(principal);
        }
    }

    [RequiresIfMatch]
    [UserScoped]
    private abstract record RenameSessionCommand : ICommand<Result>;
}
