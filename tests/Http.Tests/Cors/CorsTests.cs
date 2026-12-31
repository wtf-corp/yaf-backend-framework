using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Http;
using YAF.Http.Cors;

namespace Http.Tests.Cors;

// 08 §6 row CORS: no origin is allowed until listed, * is refused outside Development, and credentials are never allowed.
public sealed class CorsTests : IAsyncDisposable
{
    private const string Listed = "https://app.example.test";

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task APreflightFromAListedOrigin_IsAllowed()
    {
        var host = await StartAsync(Environments.Production, Listed);

        using var response = await PreflightAsync(host, Listed);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Listed);
        response.Headers.GetValues("Access-Control-Allow-Methods").Should().Equal("PUT");
        response.Headers.GetValues("Access-Control-Allow-Headers").Should().Equal("authorization,if-match");
    }

    [Fact]
    public async Task AnUnlistedOrigin_GetsNoCorsHeader()
    {
        var host = await StartAsync(Environments.Production, Listed);

        using var preflight = await PreflightAsync(host, "https://other.example.test");
        using var call = await GetAsync(host, "https://other.example.test");

        preflight.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        call.StatusCode.Should().Be(HttpStatusCode.OK);
        call.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task NoOriginListed_AllowsNone()
    {
        var host = await StartAsync(Environments.Production);

        using var preflight = await PreflightAsync(host, Listed);
        using var call = await GetAsync(host, Listed);

        preflight.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        call.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task Credentials_AreNeverAllowed()
    {
        var host = await StartAsync(Environments.Production, Listed);

        using var preflight = await PreflightAsync(host, Listed);
        using var call = await GetAsync(host, Listed);

        preflight.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Listed);
        preflight.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
        call.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Listed);
        call.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task StarOutsideDevelopment_FailsTheStart()
    {
        var start = () => StartAsync(Environments.Production, "*");

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain("Cors:AllowedOrigins");
    }

    // Configuration files merge lists by index, so * and an origin can meet without anyone writing them side by side.
    [Fact]
    public async Task AnyOriginWithAnotherInDevelopment_FailsTheStart()
    {
        var start = () => StartAsync(Environments.Development, "*", "https://app.example.com");

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain("Cors:AllowedOrigins").And.Contain("* must be the only entry").And.NotContain("app.example.com");
    }

    [Fact]
    public async Task AnEntryThatIsNoOrigin_FailsTheStart()
    {
        var start = () => StartAsync(Environments.Production, "https://app.example.test/");

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain("Cors:AllowedOrigins").And.NotContain("app.example.test");
    }

    [Fact]
    public async Task StarInDevelopment_Starts()
    {
        var host = await StartAsync(Environments.Development, "*");

        using var response = await PreflightAsync(host, "https://any.example.test");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal("*");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task AddCors_IsIdempotent()
    {
        var host = await StartAsync(Environments.Production, [Listed], static http => http.AddCors().AddCors());

        using var response = await PreflightAsync(host, Listed);

        response.Headers.GetValues("Access-Control-Allow-Origin").Should().Equal(Listed);
        host.Services.GetServices<YafOptionsSection>().Should()
            .ContainSingle(static section => section.OptionsType == typeof(YafCorsOptions))
            .Which.Should().Be(new YafOptionsSection(typeof(YafCorsOptions), "Cors", Reloadable: false));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A preflight carries no credential: the CORS step answers it before authentication and authorization.
    private static async Task<HttpResponseMessage> PreflightAsync(HttpTestHost host, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, new Uri("/sessions", UriKind.Relative));
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "PUT");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,if-match");
        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpTestHost host, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/sessions", UriKind.Relative));
        request.Headers.Add("Origin", origin);
        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private Task<HttpTestHost> StartAsync(string environment, params string[] origins) =>
        StartAsync(environment, origins, static http => http.AddCors());

    private async Task<HttpTestHost> StartAsync(string environment, string[] origins, Action<YafHttpBuilder> configure)
    {
        // Anonymous: these tests check CORS, not authorization, which would refuse an endpoint that declares nothing (08 §2).
        var host = new HttpTestHost(
            static app => app.MapGet("/sessions", static () => "sessions").AllowAnonymous(),
            static services => services.AddYafApplication(static _ => { }),
            builder =>
            {
                // The builder's environment is fixed to Production by the test host and is not the instance the services receive.
                builder.Environment.EnvironmentName = environment;
                builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
                builder.Configuration.AddInMemoryCollection(
                    origins.Select(static (origin, index) => KeyValuePair.Create<string, string?>($"Cors:AllowedOrigins:{index}", origin)));
                builder.AddYafHttp(configure);
            });
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
