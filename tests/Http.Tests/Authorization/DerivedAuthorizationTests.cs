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
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authorization;

namespace Http.Tests.Authorization;

// 08 §2, §7 and 09 §4 item 7: .Dispatches<TRequest>() derives the edge check from the request type's marker, so the permission is
// declared once, on the request. A [SystemOnly] request, or one without exactly one marker, cannot be mapped (fail at startup).
public sealed class DerivedAuthorizationTests : IAsyncDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a02"));

    private readonly InProcessIssuer _issuer = new();
    private HttpTestHost? _host;

    [Fact]
    public async Task RequiresPermissionRequest_Is403AtTheEdgeWithoutAnAttribute()
    {
        var host = await StartAsync(Map);

        using var response = await SendAsync(host, "/delete", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response)).Should().Be(AuthorizationErrors.Forbidden.Code);
    }

    [Fact]
    public async Task RequiresPermissionRequest_WithThePermission_Passes()
    {
        var host = await StartAsync(Map);

        using var response = await SendAsync(host, "/export", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task UserScopedRequest_NeedsAnAuthenticatedCaller()
    {
        var host = await StartAsync(Map);

        using var response = await SendAsync(host, "/profile", token: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeAsync(response)).Should().Be(AuthorizationErrors.Unauthenticated.Code);
    }

    [Fact]
    public async Task UserScopedRequest_WithAnAuthenticatedCaller_Passes()
    {
        var host = await StartAsync(Map);

        using var response = await SendAsync(host, "/profile", _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnonymousRequest_IsOpen()
    {
        var host = await StartAsync(Map);

        using var response = await SendAsync(host, "/ping", token: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public void SystemOnlyRequest_ThrowsWhenTheEndpointIsBuilt()
    {
        // What .Dispatches<PurgeSessionsCommand>() calls. The generic call is YAF8003 at build time; this proves the refusal behind it.
        var build = () => CreateHost(static app =>
            DispatchedRequest.AddTo(app.MapPost("/purge", static () => TypedResults.Ok()), typeof(PurgeSessionsCommand)));

        build.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PurgeSessionsCommand)}*");
    }

    [Fact]
    public void RequestWithoutAMarker_Throws()
    {
        var build = () => CreateHost(static app => app.MapGet("/undeclared", static () => TypedResults.Ok()).Dispatches<UndeclaredQuery>());

        build.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(UndeclaredQuery)}*");
    }

    [Fact]
    public async Task Metadata_NamesTheRequestType()
    {
        var host = await StartAsync(Map);

        var dispatched = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>().Single(endpoint => endpoint.RoutePattern.RawText == "/export")
            .Metadata.GetMetadata<DispatchedRequest>();

        dispatched.Should().NotBeNull();
        dispatched!.RequestType.Should().Be<ExportSessionsQuery>();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }

        _issuer.Dispose();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false))
            .GetProperty("code").GetString();

    private static void Map(WebApplication app)
    {
        app.MapGet("/export", static () => TypedResults.Ok()).Dispatches<ExportSessionsQuery>();
        app.MapGet("/delete", static () => TypedResults.Ok()).Dispatches<DeleteSessionCommand>();
        app.MapGet("/profile", static () => TypedResults.Ok()).Dispatches<ProfileQuery>();
        app.MapGet("/ping", static () => TypedResults.Ok()).Dispatches<PingQuery>();
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpTestHost host, string path, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Tenant-Id", s_tenant.ToString());
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpTestHost> StartAsync(Action<WebApplication> map)
    {
        var host = CreateHost(map);
        await host.StartAsync().ConfigureAwait(false);
        return host;
    }

    private HttpTestHost CreateHost(Action<WebApplication> map)
    {
        _host = new HttpTestHost(map, AddServices, AddAuthentication);
        return _host;
    }

    private static void AddServices(IServiceCollection services) => services
        .AddSingleton<IPermissionEvaluator>(new GrantsExport())
        .AddYafApplication(static _ => { });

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

    private abstract class SessionCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("export"), Permission.Define("delete"));
    }

    [RequiresPermission("sessions", "export")]
    private abstract record ExportSessionsQuery : IQuery<Result>;

    [RequiresPermission("sessions", "delete")]
    private abstract record DeleteSessionCommand : ICommand<Result>;

    [UserScoped]
    private abstract record ProfileQuery : IQuery<Result>;

    [AllowAnonymousRequest]
    private abstract record PingQuery : IQuery<Result>;

    [SystemOnly]
    private abstract record PurgeSessionsCommand : ICommand<Result>;

    private abstract record UndeclaredQuery : IQuery<Result>;
}
