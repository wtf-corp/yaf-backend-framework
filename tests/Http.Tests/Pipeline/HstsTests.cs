using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;

namespace Http.Tests.Pipeline;

// 08 §6 row HSTS: one year with subdomains, and HTTP redirected to HTTPS, outside Development only. The test client speaks HTTP to
// 127.0.0.1, which the platform's HSTS skips; an HTTPS request is one that the trusted proxy 127.0.0.1 forwards for a named host.
public sealed class HstsTests : IAsyncDisposable
{
    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task OutsideDevelopment_SendsOneYearWithSubdomains()
    {
        var host = await StartAsync(Environments.Production);

        using var response = await SendForwardedHttpsAsync(host);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues("Strict-Transport-Security").Should().Equal("max-age=31536000; includeSubDomains");
    }

    [Fact]
    public async Task OutsideDevelopment_RedirectsHttp()
    {
        var host = await StartAsync(Environments.Production);

        using var response = await SendHttpAsync(host);

        response.StatusCode.Should().Be(HttpStatusCode.TemporaryRedirect);
        response.Headers.Location.Should().Be(new Uri("https://127.0.0.1:8443/seen"));
    }

    [Fact]
    public async Task InDevelopment_NeitherHeaderNorRedirect()
    {
        var host = await StartAsync(Environments.Development);

        using var https = await SendForwardedHttpsAsync(host);
        using var http = await SendHttpAsync(host);

        https.StatusCode.Should().Be(HttpStatusCode.OK);
        https.Headers.Contains("Strict-Transport-Security").Should().BeFalse();
        http.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseMessage> SendForwardedHttpsAsync(HttpTestHost host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/seen", UriKind.Relative));
        request.Headers.Host = "api.example.test";
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");
        request.Headers.Add("X-Forwarded-Proto", "https");
        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // Its own client, which does not follow the redirect to a port nobody listens on.
    private static async Task<HttpResponseMessage> SendHttpAsync(HttpTestHost host)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { BaseAddress = host.Client.BaseAddress };
        return await client.GetAsync(new Uri("/seen", UriKind.Relative), TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpTestHost> StartAsync(string environment)
    {
        // Anonymous: these tests check transport security, not authorization, which would refuse an endpoint that declares nothing (08 §2).
        var host = new HttpTestHost(
            static app => app.MapGet("/seen", static () => "seen").AllowAnonymous(),
            static services => services.AddYafApplication(static _ => { }),
            builder =>
            {
                // The builder's environment is fixed to Production by the test host and is not the instance the services receive.
                builder.Environment.EnvironmentName = environment;
                builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Http:TrustedProxies:0"] = "127.0.0.1",
                    ["HTTPS_PORT"] = "8443",
                });
            });
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
