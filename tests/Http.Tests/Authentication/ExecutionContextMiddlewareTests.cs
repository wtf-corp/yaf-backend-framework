using System.Net;
using System.Net.Http.Headers;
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
using YAF.Http.Authentication;
using YAF.Http.Authorization;

namespace Http.Tests.Authentication;

// 04 §7 (HTTP row) and 08 §1 (order): with AddAuthentication, UseYafHttp runs authentication, then begins the request's execution context
// (the caller as actor, the resolved tenant, no initiator, a new correlation id, origin http), then authorization.
public sealed class ExecutionContextMiddlewareTests : IAsyncDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a01"));

    private static readonly string[] s_methods = ["pwd", "mfa"];

    private readonly InProcessIssuer _issuer = new();
    private HttpTestHost? _host;

    [Fact]
    public async Task AuthenticatedRequest_HasUserActorAndTenant()
    {
        await StartAsync();

        var context = await SendAsync(_issuer.CreateToken(), s_tenant);

        context.Kind.Should().Be(nameof(PrincipalKind.User));
        context.UserId.Should().Be(UserIdDerivation.Derive(InProcessIssuer.Authority, "user-0001").Value);
        context.Tenant.Should().Be(s_tenant.Value);
        context.HasInitiator.Should().BeFalse();
    }

    [Fact]
    public async Task AnonymousRequest_HasAnonymousActor()
    {
        await StartAsync();

        var context = await SendAsync(token: null, tenant: null);

        context.Kind.Should().Be(nameof(PrincipalKind.Anonymous));
        context.UserId.Should().BeNull();
        context.Tenant.Should().BeNull();
    }

    [Fact]
    public async Task Origin_IsHttp()
    {
        await StartAsync();

        var context = await SendAsync(_issuer.CreateToken(), s_tenant);

        context.Origin.Should().Be("http");
    }

    [Fact]
    public async Task EachRequest_HasItsOwnCorrelationId()
    {
        await StartAsync();

        var first = await SendAsync(_issuer.CreateToken(), s_tenant);
        var second = await SendAsync(_issuer.CreateToken(), s_tenant);

        first.CorrelationId.Should().NotBe(Guid.Empty);
        second.CorrelationId.Should().NotBe(Guid.Empty).And.NotBe(first.CorrelationId);
    }

    [Fact]
    public async Task Amr_And_Acr_ReachThePrincipal()
    {
        await StartAsync();
        var token = _issuer.CreateToken(static token =>
        {
            token.Claims["amr"] = s_methods;
            token.Claims["acr"] = "urn:example:loa:2";
        });

        var context = await SendAsync(token, s_tenant);

        context.Amr.Should().Equal("pwd", "mfa");
        context.Acr.Should().Be("urn:example:loa:2");
    }

    [Fact]
    public async Task APostWithAnIdempotencyKey_PutsItInTheContext()
    {
        await StartAsync();

        var context = await SendAsync(_issuer.CreateToken(), s_tenant, HttpMethod.Post, "order-0001");

        context.IdempotencyKey.Should().Be("order-0001");
    }

    [Fact]
    public async Task AGetWithTheHeader_IgnoresIt()
    {
        await StartAsync();

        var context = await SendAsync(_issuer.CreateToken(), s_tenant, HttpMethod.Get, "order-0001");

        context.IdempotencyKey.Should().BeNull();
    }

    [Fact]
    public async Task AMalformedKey_IsTakenAsSent()
    {
        // The check runs after authorization (08 §1, deviation 5): authorization sees the key in the context, then the check refuses it.
        await StartAsync();
        var key = new string('k', 129);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/permitted", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        request.Headers.Add("X-Tenant-Id", s_tenant.ToString());
        request.Headers.Add("Idempotency-Key", key);

        using var response = await _host!.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        _host.Services.GetRequiredService<SeenKey>().Value.Should().Be(key);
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

    private async Task<ContextView> SendAsync(string? token, TenantId? tenant, HttpMethod? method = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, new Uri("/context", UriKind.Relative));
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (tenant is { } id)
        {
            request.Headers.Add("X-Tenant-Id", id.ToString());
        }

        using var response = await _host!.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
        return (await response.Content.ReadFromJsonAsync<ContextView>(TestContext.Current.CancellationToken).ConfigureAwait(false))!;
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
        .AddSingleton(new SeenKey())
        .AddScoped<IPermissionEvaluator>(static provider =>
            new GrantedTenant(provider.GetRequiredService<IExecutionContextAccessor>(), provider.GetRequiredService<SeenKey>()))
        .AddYafApplication(static _ => { });

    // "/context" answers with the request's execution context. Anonymous: these tests check the context, not authorization, which would
    // refuse an endpoint that declares nothing (08 §2). "/permitted" lets GrantedTenant see the context during authorization.
    private static void Map(WebApplication app)
    {
        app.MapPost("/permitted", static () => "permitted").RequirePermission("orders", "submit");
        MapContext(app);
    }

    private static void MapContext(WebApplication app) => app.MapMethods("/context", ["GET", "POST"], static (IExecutionContextAccessor accessor) =>
    {
        var context = accessor.Current;
        var actor = context.Actor;
        return new ContextView(
            actor.Kind.ToString(),
            actor.UserId?.Value,
            context.TenantId?.Value,
            context.Initiator is not null,
            context.CorrelationId.Value,
            context.Origin,
            actor.AuthenticationMethods,
            actor.AuthenticationContext,
            context.IdempotencyKey);
    }).AllowAnonymous();

    private sealed record ContextView(
        string? Kind,
        Guid? UserId,
        Guid? Tenant,
        bool HasInitiator,
        Guid CorrelationId,
        string? Origin,
        IReadOnlyList<string> Amr,
        string? Acr,
        string? IdempotencyKey);

    // The idempotency key of the context GrantedTenant was last asked in.
    private sealed class SeenKey
    {
        public string? Value { get; set; }
    }

    // Grants every permission in s_tenant, and records the idempotency key of the context it was asked in.
    private sealed class GrantedTenant(IExecutionContextAccessor accessor, SeenKey seen) : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct)
        {
            seen.Value = accessor.Current.IdempotencyKey;
            return ValueTask.FromResult(tenant == s_tenant);
        }

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(tenant == s_tenant);
    }
}
