using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Http.Tests.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authorization;

namespace Http.Tests.Authorization;

// 08 §2 and 09 §1 S1: an endpoint that declares [RequirePermission] is refused at the edge without the permission in the request's tenant;
// one that declares nothing is refused by the default policy (authenticated, then denied); an anonymous caller is challenged. 09 §8: each
// refusal at the edge (403) records authz.denied; an allowed request and a challenge (401) record none.
public sealed class EdgePermissionTests : IAsyncDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a01"));

    private readonly InProcessIssuer _issuer = new();
    private readonly List<SecurityEvent> _events = [];
    private readonly HttpTestHost _host;

    public EdgePermissionTests() => _host = new HttpTestHost(Map, AddServices, AddAuthentication);

    [Fact]
    public async Task EndpointWithTheAttribute_WithoutThePermission_Is403()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/delete", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response)).Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    public async Task WithThePermission_Passes()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/export", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EndpointWithoutADeclaration_IsDenied()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/undeclared", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response)).Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    public async Task EndpointWithTheAttribute_WithoutThePermission_RecordsAuthzDenied()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/delete", _issuer.CreateToken());

        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Severity, recorded.Outcome, recorded.Reason)
            .Should().Be((SecurityEventTypes.AuthzDenied, SecurityEventSeverity.Warning, SecurityEventOutcome.Denied, AuthorizationErrors.Forbidden.Code));
        recorded.Resource.Should().Be(Endpoint("/delete").DisplayName);
    }

    [Fact]
    public async Task DispatchedEndpoint_WithoutThePermission_RecordsTheRequestType()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/dispatched-delete", _issuer.CreateToken());

        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Resource).Should().Be((SecurityEventTypes.AuthzDenied, nameof(DeleteSessionCommand)));
    }

    [Fact]
    public async Task EndpointWithoutADeclaration_RecordsAuthzDenied()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/undeclared", _issuer.CreateToken());

        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Outcome, recorded.Reason)
            .Should().Be((SecurityEventTypes.AuthzDenied, SecurityEventOutcome.Denied, AuthorizationErrors.Forbidden.Code));
    }

    [Fact]
    public async Task WithThePermission_RecordsNoDenial()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/export", _issuer.CreateToken());

        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task Anonymous_OnAProtectedEndpoint_RecordsNoAuthzDenied()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/export", token: null);

        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task RequirePermission_OnARoute_AddsTheAttribute()
    {
        await _host.StartAsync();

        var attribute = Endpoint("/route-export").Metadata.GetMetadata<RequirePermissionAttribute>();

        (attribute?.Feature, attribute?.Permission).Should().Be(("sessions", "export"));
    }

    [Fact]
    public async Task CrossTenant_OnARoute_AddsTheAttribute()
    {
        await _host.StartAsync();

        var attribute = Endpoint("/route-cross-tenant").Metadata.GetMetadata<CrossTenantAttribute>();

        attribute.Should().NotBeNull();
    }

    [Fact]
    public async Task Anonymous_OnAProtectedEndpoint_Is401()
    {
        await _host.StartAsync();

        using var response = await SendAsync("/export", token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeAsync(response)).Should().Be(AuthorizationErrors.Unauthenticated.Code);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        _issuer.Dispose();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false))
            .GetProperty("code").GetString();

    private static void Map(WebApplication app)
    {
        app.MapGet("/export", [RequirePermission("sessions", "export")] static () => TypedResults.Ok());
        app.MapGet("/delete", [RequirePermission("sessions", "delete")] static () => TypedResults.Ok());
        app.MapGet("/undeclared", static () => TypedResults.Ok());
        app.MapGet("/route-export", static () => TypedResults.Ok()).RequirePermission("sessions", "export");
        app.MapGet("/route-cross-tenant", static () => TypedResults.Ok()).RequirePermission("sessions", "export").CrossTenant();
        app.MapGet("/dispatched-delete", static () => TypedResults.Ok()).Dispatches<DeleteSessionCommand>();
    }

    private void AddServices(IServiceCollection services) => services
        .AddSingleton<IPermissionEvaluator>(new GrantsExport())
        .AddYafApplication(static _ => { })
        .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events));

    private RouteEndpoint Endpoint(string route) => _host.Services.GetRequiredService<EndpointDataSource>().Endpoints
        .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == route);

    private async Task<HttpResponseMessage> SendAsync(string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Tenant-Id", s_tenant.ToString());
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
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

    // Grants sessions/export, and nothing else, in the test's tenant.
    private sealed class GrantsExport : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(tenant == s_tenant && (feature, permission) == ("sessions", "export"));

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(tenant == s_tenant);
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }

    [RequiresPermission("sessions", "delete")]
    private abstract record DeleteSessionCommand : ICommand<Result>;
}
