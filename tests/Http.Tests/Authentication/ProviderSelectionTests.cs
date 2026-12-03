using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Http;

namespace Http.Tests.Authentication;

// 09 §3 (several providers): a token is validated by the provider whose authority is its issuer, and the name of a provider is a label only.
// Two in-process issuers give two providers; the second serves its metadata under its own authority.
public sealed class ProviderSelectionTests : IAsyncDisposable
{
    private const string SecondAuthority = "https://second.example.test/";

    private readonly InProcessIssuer _first = new();
    private readonly InProcessIssuer _second = new();
    private BearerHost? _host;

    // The host reads no metadata once its requests have been answered, so the issuers go first.
    public ValueTask DisposeAsync()
    {
        _first.Dispose();
        _second.Dispose();
        return _host?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    [Fact]
    public async Task TokenOfTheSecondProvider_IsValidatedByIt()
    {
        var host = await StartAsync("one", "two");

        var (second, _) = await host.SendAsync(_second.CreateToken(token => token.Issuer = SecondAuthority));
        var (first, _) = await host.SendAsync(_first.CreateToken());

        second.Should().Be(HttpStatusCode.OK);
        first.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UnknownIssuer_IsRefused()
    {
        var host = await StartAsync("one", "two");

        var (status, body) = await host.SendAsync(_first.CreateToken(token => token.Issuer = "https://unknown.example.test/"));

        status.Should().Be(HttpStatusCode.Unauthorized);
        body.Should().Be("SecurityTokenInvalidIssuerException");
    }

    [Fact]
    public async Task TokenOfOneProvider_SignedByTheOther_IsRefused()
    {
        var host = await StartAsync("one", "two");

        var (status, body) = await host.SendAsync(_first.CreateToken(token => token.Issuer = SecondAuthority));

        status.Should().Be(HttpStatusCode.Unauthorized);
        body.Should().Be("SecurityTokenInvalidSignatureException");
    }

    [Theory]
    [InlineData("one", "two")]
    [InlineData("zulu", "alpha")]
    public async Task RenamingAProvider_ChangesNothing(string firstName, string secondName)
    {
        var host = await StartAsync(firstName, secondName);

        var (second, _) = await host.SendAsync(_second.CreateToken(token => token.Issuer = SecondAuthority));
        var (first, _) = await host.SendAsync(_first.CreateToken());

        second.Should().Be(HttpStatusCode.OK);
        first.Should().Be(HttpStatusCode.OK);
    }

    // Two providers and no top-level authority; every bearer scheme reads its metadata through the router.
    private async Task<BearerHost> StartAsync(string firstName, string secondName)
    {
        _host = new BearerHost(builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"Auth:Jwt:Providers:{firstName}:Authority"] = InProcessIssuer.Authority,
                [$"Auth:Jwt:Providers:{firstName}:Audiences:0"] = InProcessIssuer.Audience,
                [$"Auth:Jwt:Providers:{secondName}:Authority"] = SecondAuthority,
                [$"Auth:Jwt:Providers:{secondName}:Audiences:0"] = InProcessIssuer.Audience,
            });
            builder.AddYafHttp(http => http.AddAuthentication());
            builder.Services.ConfigureAll<JwtBearerOptions>(options => options.BackchannelHttpHandler = new Router(_first, _second));
        });
        await _host.StartAsync().ConfigureAwait(false);
        return _host;
    }

    // Serves the first issuer's documents under its authority and the second's under SecondAuthority, with its issuer and key set address
    // rewritten to that authority.
    private sealed class Router(InProcessIssuer first, InProcessIssuer second) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isSecond = request.RequestUri?.Host == new Uri(SecondAuthority).Host;
            using var invoker = new HttpMessageInvoker(isSecond ? second.MetadataHandler : first.MetadataHandler, disposeHandler: false);
            var response = await invoker.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!isSecond || !response.IsSuccessStatusCode)
            {
                return response;
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            response.Content = new StringContent(body.Replace(InProcessIssuer.Authority, SecondAuthority, StringComparison.Ordinal));
            return response;
        }
    }
}
