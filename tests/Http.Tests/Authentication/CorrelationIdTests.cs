using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Http;

namespace Http.Tests.Authentication;

// 12 §1 (correlation id): the request's execution context takes its correlation id from the W3C baggage entry yaf.correlation_id when it
// holds a valid id; otherwise, and for every other baggage entry, the context gets a new id.
public sealed class CorrelationIdTests : IAsyncDisposable
{
    private const string Incoming = "0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a77";

    private readonly InProcessIssuer _issuer = new();
    private HttpTestHost? _host;

    [Fact]
    public async Task Request_BaggageCarriesAValidId_ContextUsesIt()
    {
        await StartAsync();

        var id = await SendAsync($"yaf.correlation_id={Incoming}");

        id.Should().Be(Guid.Parse(Incoming));
    }

    [Fact]
    public async Task Request_NoBaggage_GetsANewId()
    {
        await StartAsync();

        var id = await SendAsync(baggage: null);

        id.Should().NotBe(Guid.Empty).And.NotBe(Guid.Parse(Incoming));
    }

    [Theory]
    [InlineData("yaf.correlation_id=not-an-id")]
    [InlineData("yaf.correlation_id=00000000-0000-0000-0000-000000000000")]
    [InlineData("yaf.correlation_id=0193a4b56c7d7e8f9a0b1c2d3e4f5a77")]
    [InlineData("yaf.correlation_id={0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a77}")]
    [InlineData("yaf.correlation_id=")]
    public async Task Request_MalformedId_GetsANewId(string baggage)
    {
        await StartAsync();

        var id = await SendAsync(baggage);

        id.Should().NotBe(Guid.Empty).And.NotBe(Guid.Parse(Incoming));
    }

    [Fact]
    public async Task Request_OtherBaggage_IsIgnored()
    {
        await StartAsync();

        var id = await SendAsync($"correlation_id={Incoming},yaf.tenant_id={Incoming}");

        id.Should().NotBe(Guid.Empty).And.NotBe(Guid.Parse(Incoming));
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }

        _issuer.Dispose();
    }

    private async Task StartAsync()
    {
        _host = new HttpTestHost(Map, AddServices, AddAuthentication);
        await _host.StartAsync().ConfigureAwait(false);
    }

    private async Task<Guid> SendAsync(string? baggage)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/correlation", UriKind.Relative));
        if (baggage is not null)
        {
            request.Headers.TryAddWithoutValidation("baggage", baggage);
        }

        using var response = await _host!.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
        return await response.Content.ReadFromJsonAsync<Guid>(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private void AddAuthentication(WebApplicationBuilder builder)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(http => http.AddAuthentication());
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = _issuer.MetadataHandler);
    }

    private static void AddServices(IServiceCollection services) => services
        .AddSingleton<IPermissionEvaluator>(new NoGrants())
        .AddYafApplication(static _ => { });

    // Answers with the correlation id of the request's execution context. Anonymous: these tests check the context, not authorization.
    private static void Map(WebApplication app) => app.MapGet(
        "/correlation", static (IExecutionContextAccessor accessor) => accessor.Current.CorrelationId.Value).AllowAnonymous();

    private sealed class NoGrants : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(false);

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(false);
    }
}
