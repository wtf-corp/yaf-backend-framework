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
        await StartAsync(withAuthentication: true);

        var context = await SendAsync(_issuer.CreateToken(), s_tenant);

        context.Kind.Should().Be(nameof(PrincipalKind.User));
        context.UserId.Should().Be(UserIdDerivation.Derive(InProcessIssuer.Authority, "user-0001").Value);
        context.Tenant.Should().Be(s_tenant.Value);
        context.HasInitiator.Should().BeFalse();
    }

    [Fact]
    public async Task AnonymousRequest_HasAnonymousActor()
    {
        await StartAsync(withAuthentication: true);

        var context = await SendAsync(token: null, tenant: null);

        context.Kind.Should().Be(nameof(PrincipalKind.Anonymous));
        context.UserId.Should().BeNull();
        context.Tenant.Should().BeNull();
    }

    [Fact]
    public async Task Origin_IsHttp()
    {
        await StartAsync(withAuthentication: true);

        var context = await SendAsync(_issuer.CreateToken(), s_tenant);

        context.Origin.Should().Be("http");
    }

    [Fact]
    public async Task EachRequest_HasItsOwnCorrelationId()
    {
        await StartAsync(withAuthentication: true);

        var first = await SendAsync(_issuer.CreateToken(), s_tenant);
        var second = await SendAsync(_issuer.CreateToken(), s_tenant);

        first.CorrelationId.Should().NotBe(Guid.Empty);
        second.CorrelationId.Should().NotBe(Guid.Empty).And.NotBe(first.CorrelationId);
    }

    [Fact]
    public async Task Amr_And_Acr_ReachThePrincipal()
    {
        await StartAsync(withAuthentication: true);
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
    public async Task WithoutAddAuthentication_NothingIsInstalled()
    {
        await StartAsync(withAuthentication: false);

        var context = await SendAsync(token: null, tenant: s_tenant);

        context.Kind.Should().BeNull();
        var registered = _host!.Services.GetRequiredService<IServiceProviderIsService>();
        registered.IsService(typeof(ExecutionContextMiddleware)).Should().BeFalse();
        registered.IsService(typeof(TenantResolution)).Should().BeFalse();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }

        _issuer.Dispose();
    }

    private async Task StartAsync(bool withAuthentication)
    {
        _host = new HttpTestHost(Map, AddServices, withAuthentication ? AddAuthentication : null);
        await _host.StartAsync().ConfigureAwait(false);
    }

    private async Task<ContextView> SendAsync(string? token, TenantId? tenant)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/context", UriKind.Relative));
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
        .AddSingleton<IPermissionEvaluator>(new GrantedTenant())
        .AddYafApplication(static _ => { });

    // Answers with the request's execution context, or with an empty view when the request has none.
    // Anonymous: these tests check the context, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app) => app.MapGet("/context", static (IExecutionContextAccessor accessor) =>
    {
        IExecutionContext context;
        try
        {
            context = accessor.Current;
        }
        catch (MissingExecutionContextException)
        {
            return new ContextView(null, null, null, false, Guid.Empty, null, [], null);
        }

        var actor = context.Actor;
        return new ContextView(
            actor.Kind.ToString(),
            actor.UserId?.Value,
            context.TenantId?.Value,
            context.Initiator is not null,
            context.CorrelationId.Value,
            context.Origin,
            actor.AuthenticationMethods,
            actor.AuthenticationContext);
    }).AllowAnonymous();

    private sealed record ContextView(
        string? Kind, Guid? UserId, Guid? Tenant, bool HasInitiator, Guid CorrelationId, string? Origin, IReadOnlyList<string> Amr, string? Acr);

    private sealed class GrantedTenant : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(tenant == s_tenant);

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(tenant == s_tenant);
    }
}
