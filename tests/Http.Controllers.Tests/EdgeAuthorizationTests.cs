using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using Http.Controllers.Tests;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authorization;
using YAF.Http.Controllers;
using YAF.Http.Controllers.Registration;

// Until the generator of T39 writes it, the registry of this assembly is written by hand.
[assembly: YafControllerActions(typeof(EdgeAuthorizationTests.HandWrittenRegistry))]

namespace Http.Controllers.Tests;

// 08 §2 and §7 item 2 (edge half): a controller action takes its edge check from the marker of the request it dispatches, found in the
// assembly's registry or named with [Dispatches], as .Dispatches<TRequest>() gives a minimal API endpoint. The caller holds sessions/export
// in the test's tenant and nothing else.
public sealed class EdgeAuthorizationTests : IAsyncDisposable
{
    private const string Authority = "https://issuer.example.test/";
    private const string Audience = "conference-api";
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a4b5-6c7d-7e8f-9a0b-1c2d3e4f5a03"));

    private readonly RSA _key = RSA.Create(2048);
    private WebApplication? _app;
    private HttpClient? _client;

    [Fact]
    public async Task AnActionDispatchingAPermissionRequest_Is403AtTheEdge()
    {
        await StartAsync(static dispatcher => new SessionsController(dispatcher));

        using var denied = await SendAsync("/sessions/delete");
        using var granted = await SendAsync("/sessions/export");

        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        granted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task ChangingTheMarker_ChangesTheEdgeMetadata()
    {
        await StartAsync(static dispatcher => new SessionsController(dispatcher));

        Endpoint(nameof(SessionsController.Export)).Metadata.GetOrderedMetadata<RequirePermissionAttribute>()
            .Should().ContainSingle().Which.Permission.Should().Be("export");
        Endpoint(nameof(SessionsController.Delete)).Metadata.GetOrderedMetadata<RequirePermissionAttribute>()
            .Should().ContainSingle().Which.Permission.Should().Be("delete");
    }

    [Fact]
    public async Task DispatchesAttribute_NamesTheRequest()
    {
        await StartAsync(static dispatcher => new SessionsController(dispatcher));

        using var response = await SendAsync("/sessions/profile", token: false);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        new HandWrittenRegistry().RequestOf(typeof(SessionsController), nameof(SessionsController.Profile)).Should().BeNull();
        Endpoint(nameof(SessionsController.Profile)).Metadata.Should().ContainInOrder(DispatchedRequestMetadata.For(typeof(ProfileQuery)));
    }

    [Fact]
    public async Task ASystemOnlyRequest_FailsTheStart()
    {
        var start = () => StartAsync(static dispatcher => new PurgeController(dispatcher));

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*{nameof(PurgeSessionsCommand)}*[SystemOnly]*");
    }

    [Fact]
    public async Task AnActionWithNeitherRequestNorDeclaration_IsDenied()
    {
        await StartAsync(static dispatcher => new SessionsController(dispatcher));

        using var response = await SendAsync("/sessions/undeclared");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var metadata = Endpoint(nameof(SessionsController.Undeclared)).Metadata;
        metadata.GetMetadata<IAllowAnonymous>().Should().BeNull();
        metadata.GetMetadata<IAuthorizeData>().Should().BeNull();
        metadata.GetMetadata<IAuthorizationRequirementData>().Should().BeNull();
        metadata.GetMetadata<AuthorizationPolicy>().Should().BeNull();
    }

    [Fact]
    public async Task TheInventory_ListsTheActionWithItsMarker()
    {
        await StartAsync(static dispatcher => new SessionsController(dispatcher));

        // AuthorizationInventory names the request from the DispatchedRequest the metadata holds, and compares the edge with its marker.
        var expected = DispatchedRequestMetadata.For(typeof(DeleteSessionCommand));
        Endpoint(nameof(SessionsController.Delete)).Metadata.Should().ContainInOrder(expected);
        Endpoint(nameof(SessionsController.Undeclared)).Metadata.Should().NotContain(expected[0]);
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync().ConfigureAwait(false);
        }

        _key.Dispose();
    }

    // A loopback host as SendTests starts, without AllowAnonymous on the controllers, and a bearer scheme that trusts this test's key.
    private async Task StartAsync<TController>(Func<IDispatcher, TController> create)
        where TController : ControllerBase
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = Authority,
            ["Auth:Jwt:Audiences:0"] = Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.Configuration = new OpenIdConnectConfiguration { Issuer = Authority };
            options.Configuration.SigningKeys.Add(new RsaSecurityKey(_key) { KeyId = "test-key" });
        });
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        builder.Services.AddSingleton<IPermissionEvaluator>(new GrantsExport());
        builder.Services.AddYafApplication(static _ => { });
        builder.Services.AddSingleton<IDispatcher>(new SucceedingDispatcher());
        builder.Services.AddTransient(services => create(services.GetRequiredService<IDispatcher>()));
        builder.Services.AddYafControllers()
            .ConfigureApplicationPartManager(static parts => parts.FeatureProviders.Add(new OneController(typeof(TController))))
            .AddControllersAsServices();
        _app = builder.Build();
        _app.UseYafHttp();
        _app.MapControllers();
        await _app.StartAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        _client = new HttpClient { BaseAddress = new Uri(_app.Urls.Single()) };
    }

    private RouteEndpoint Endpoint(string action) =>
        _app!.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName == action);

    private async Task<HttpResponseMessage> SendAsync(string path, bool token = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Tenant-Id", s_tenant.ToString());
        if (token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", CreateToken());
        }

        return await _client!.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private string CreateToken()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Authority,
            Audience = Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "user-0001" },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_key) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256),
        });
    }

    // The registry the generator will emit: Undeclared is not listed, Profile is named with [Dispatches].
    internal sealed class HandWrittenRegistry : IActionRequestRegistry
    {
        public Type? RequestOf(Type controller, string action) => (controller.Name, action) switch
        {
            (nameof(SessionsController), nameof(SessionsController.Export)) => typeof(ExportSessionsQuery),
            (nameof(SessionsController), nameof(SessionsController.Delete)) => typeof(DeleteSessionCommand),
            (nameof(PurgeController), nameof(PurgeController.Purge)) => typeof(PurgeSessionsCommand),
            _ => null,
        };
    }

    [Route("sessions")]
    private sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpGet("export")]
        public Task<IActionResult> Export(CancellationToken ct) => Send(new ExportSessionsQuery(), ct);

        [HttpGet("delete")]
        public Task<IActionResult> Delete(CancellationToken ct) => Send(new DeleteSessionCommand(), ct);

        [HttpGet("profile")]
        [Dispatches(typeof(ProfileQuery))]
        public Task<IActionResult> Profile(CancellationToken ct) => Send(new ProfileQuery(), ct);

        [HttpGet("undeclared")]
        public OkResult Undeclared() => Ok();
    }

    [Route("purge")]
    private sealed class PurgeController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpPost]
        public Task<IActionResult> Purge(CancellationToken ct) => Send(new PurgeSessionsCommand(), ct);
    }

    private abstract class SessionCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("export"), Permission.Define("delete"));
    }

    [RequiresPermission("sessions", "export")]
    private sealed record ExportSessionsQuery : IQuery<Result>;

    [RequiresPermission("sessions", "delete")]
    private sealed record DeleteSessionCommand : ICommand<Result>;

    [UserScoped]
    private sealed record ProfileQuery : IQuery<Result>;

    [SystemOnly]
    private sealed record PurgeSessionsCommand : ICommand<Result>;

    private sealed class SucceedingDispatcher : IDispatcher
    {
        public ValueTask<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct = default) =>
            ValueTask.FromResult((TResult)(object)Result.Success());

        public IAsyncEnumerable<TItem> StreamAsync<TItem>(IStreamQuery<TItem> query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoGrants : IPrivilegeSource
    {
        public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant>());
    }

    private sealed class GrantsExport : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(tenant == s_tenant && (feature, permission) == ("sessions", "export"));

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(tenant == s_tenant);
    }

    private sealed class OneController(Type controller) : IApplicationFeatureProvider<ControllerFeature>
    {
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature) => feature.Controllers.Add(controller.GetTypeInfo());
    }
}
