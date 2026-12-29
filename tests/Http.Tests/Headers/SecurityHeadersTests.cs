using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;

namespace Http.Tests.Headers;

// 08 §6 row Headers, 09 §7 (output). xUnit creates an instance per test, so each test has a host of its own.
public sealed class SecurityHeadersTests : IAsyncLifetime
{
    private readonly HttpTestHost _host = new(Map, AddServices);

    [Fact]
    public async Task EveryResponse_CarriesTheHeaders()
    {
        using var response = await GetAsync(_host, "/ok");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        Header(response, "Referrer-Policy").Should().Be("no-referrer");
        Header(response, "Content-Security-Policy").Should().Be("default-src 'none'; frame-ancestors 'none'");
        Header(response, "Permissions-Policy").Should().Be("accelerometer=(), camera=(), geolocation=(), microphone=(), payment=(), usb=()");
    }

    [Fact]
    public async Task AProblemDocument_CarriesThem()
    {
        using var response = await GetAsync(_host, "/failing");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        Header(response, "Referrer-Policy").Should().Be("no-referrer");
        Header(response, "Content-Security-Policy").Should().Be("default-src 'none'; frame-ancestors 'none'");
        Header(response, "Permissions-Policy").Should().StartWith("accelerometer=()");
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
    }

    [Fact]
    public async Task CacheControl_IsNoStore()
    {
        using var response = await GetAsync(_host, "/ok");

        Header(response, "Cache-Control").Should().Be("no-store");
    }

    [Fact]
    public async Task CacheControl_WithAnETag_IsPrivateNoCache()
    {
        using var response = await GetAsync(_host, "/tagged");

        response.Headers.ETag!.Tag.Should().Be("\"7\"");
        // HttpClient parses the header and writes its directives in an order of its own.
        response.Headers.CacheControl.Should().BeEquivalentTo(new { Private = true, NoCache = true, NoStore = false });
    }

    [Fact]
    public async Task AnEndpointsOwnCacheControl_Stays()
    {
        using var response = await GetAsync(_host, "/cached");

        Header(response, "Cache-Control").Should().Be("public, max-age=60");
    }

    // The platform's exception handler writes no-cache,no-store on its path; 08 §6 asks for no-store there too.
    [Fact]
    public async Task AMalformedBody_IsNoStore()
    {
        using var body = new StringContent("{", Encoding.UTF8, "application/json");

        using var response = await _host.Client.PostAsync(new Uri("/notes", UriKind.Relative), body, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("core.request.malformed");
        Header(response, "Cache-Control").Should().Be("no-store");
    }

    [Fact]
    public async Task AnUnhandledException_IsNoStore()
    {
        using var response = await GetAsync(_host, "/failing");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        Header(response, "Cache-Control").Should().Be("no-store");
    }

    [Fact]
    public async Task AnETagSetBeforeTheException_IsNoStore()
    {
        using var response = await GetAsync(_host, "/tagged-failing");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Headers.ETag.Should().BeNull();
        Header(response, "Cache-Control").Should().Be("no-store");
    }

    [Fact]
    public async Task NoServerHeader()
    {
        using var response = await GetAsync(_host, "/ok");

        response.Headers.Contains("Server").Should().BeFalse();
    }

    [Fact]
    public async Task ConfiguredPolicies_Replace_TheDefaults()
    {
        var host = new HttpTestHost(Map, AddServices, static builder => builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Http:SecurityHeaders:ContentSecurityPolicy"] = "default-src 'self'",
                ["Http:SecurityHeaders:ReferrerPolicy"] = "same-origin",
                ["Http:SecurityHeaders:PermissionsPolicy"] = "camera=()",
            }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            using var response = await GetAsync(host, "/ok");

            Header(response, "Content-Security-Policy").Should().Be("default-src 'self'");
            Header(response, "Referrer-Policy").Should().Be("same-origin");
            Header(response, "Permissions-Policy").Should().Be("camera=()");
            Header(response, "X-Content-Type-Options").Should().Be("nosniff");
        }
    }

    [Fact]
    public async Task AnEmptyPolicy_FailsStartup()
    {
        var host = new HttpTestHost(Map, AddServices, static builder => builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Http:SecurityHeaders:ContentSecurityPolicy"] = string.Empty }));
        await using (host.ConfigureAwait(true))
        {
            var start = () => host.StartAsync().AsTask();

            (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("ContentSecurityPolicy");
        }
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static Task<HttpResponseMessage> GetAsync(HttpTestHost host, string path) =>
        host.Client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

    private static string Header(HttpResponseMessage response, string name) =>
        string.Join(", ", response.Headers.TryGetValues(name, out var values) ? values : []);

    // The request's execution context needs the application's accessor.
    private static void AddServices(IServiceCollection services) => services.AddYafApplication(static _ => { });

    private static string Fail() => throw new InvalidOperationException("Failed on purpose.");

    // Anonymous: these tests check the headers, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapGet("/ok", static () => "ok");
        anonymous.MapGet("/failing", Fail);
        anonymous.MapGet("/tagged", static (HttpContext context) =>
        {
            context.Response.Headers.ETag = "\"7\"";
            return "tagged";
        });
        anonymous.MapGet("/cached", static (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "public, max-age=60";
            return "cached";
        });
        anonymous.MapPost("/notes", static (JsonElement note) => TypedResults.Ok(note));
        anonymous.MapGet("/tagged-failing", static (HttpContext context) =>
        {
            context.Response.Headers.ETag = "\"7\"";
            return Fail();
        });
    }
}
