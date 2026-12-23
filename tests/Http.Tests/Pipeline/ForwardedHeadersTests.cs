using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using YAF.Application;

namespace Http.Tests.Pipeline;

// 08 §6 row Forwarded headers, 09 S1 (no proxy until configured). The test client connects from 127.0.0.1, which the platform's defaults
// would trust; each test says which proxy, if any, the host trusts and what the endpoint saw as the client's address and scheme.
public sealed class ForwardedHeadersTests : IAsyncDisposable
{
    private const string Client = "203.0.113.7";

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task FromAConfiguredProxy_SetsTheClientAddress()
    {
        var host = await StartAsync(new() { ["Http:TrustedProxies:0"] = "127.0.0.1" });

        var seen = await SendAsync(host);

        seen.Should().Be($"{Client} https");
    }

    [Fact]
    public async Task FromAConfiguredNetwork_SetsIt()
    {
        var host = await StartAsync(new() { ["Http:TrustedNetworks:0"] = "127.0.0.0/8" });

        var seen = await SendAsync(host);

        seen.Should().Be($"{Client} https");
    }

    [Fact]
    public async Task FromLoopback_WithNothingConfigured_IsIgnored()
    {
        var host = await StartAsync([]);

        var seen = await SendAsync(host);

        seen.Should().Be("127.0.0.1 http");
    }

    [Fact]
    public async Task FromAProxyNotConfigured_IsIgnored()
    {
        var host = await StartAsync(new() { ["Http:TrustedProxies:0"] = "10.0.0.1", ["Http:TrustedNetworks:0"] = "192.168.0.0/16" });

        var seen = await SendAsync(host);

        seen.Should().Be("127.0.0.1 http");
    }

    [Theory]
    [InlineData("Http:TrustedProxies", "not-an-address")]
    [InlineData("Http:TrustedProxies", "127.0.0.0/8")]
    [InlineData("Http:TrustedNetworks", "10.0.0.0/33")]
    [InlineData("Http:TrustedNetworks", "10.0.0.1")]
    public async Task AnInvalidAddress_FailsTheStart(string key, string value)
    {
        var starting = () => StartAsync(new() { [$"{key}:0"] = value });

        (await starting.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain(key);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<string> SendAsync(HttpTestHost host)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/seen", UriKind.Relative));
        request.Headers.Add("X-Forwarded-For", Client);
        request.Headers.Add("X-Forwarded-Proto", "https");
        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpTestHost> StartAsync(Dictionary<string, string?> settings)
    {
        // Anonymous: these tests check the forwarded headers, not authorization, which would refuse an endpoint that declares nothing (08 §2).
        var host = new HttpTestHost(
            static app => app.MapGet("/seen", static (HttpContext context) => $"{context.Connection.RemoteIpAddress} {context.Request.Scheme}")
                .AllowAnonymous(),
            static services => services.AddYafApplication(static _ => { }),
            builder => builder.Configuration.AddInMemoryCollection(settings));
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
