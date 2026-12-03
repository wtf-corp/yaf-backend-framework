using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Http.Authorization;
using YAF.Http.MinimalApis;

namespace Http.MinimalApis.Tests.Routes;

// 08 §2: the MapYaf*<TRequest> route helpers know the request type and derive the endpoint's edge check from its marker; MapYafGroup
// states the default authorization on the group, so that an endpoint of the group that declares nothing is denied, and tags the group.
public sealed class RouteHelperTests
{
    [Fact]
    public void MapYafPost_DerivesThePermissionOfItsRequest()
    {
        using var app = BuildApp();

        app.MapYafPost<DeleteSessionCommand>("/sessions/delete", static () => TypedResults.Ok());

        var endpoint = EndpointOf(app, "/sessions/delete");
        endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Should().Equal("POST");
        endpoint.Metadata.GetRequiredMetadata<RequirePermissionAttribute>().Should().BeEquivalentTo(new { Feature = "sessions", Permission = "delete" });
    }

    [Fact]
    public void MapYafGet_DerivesTheMarkerOfItsRequest()
    {
        using var app = BuildApp();

        app.MapYafGet<ProfileQuery>("/profile", static () => TypedResults.Ok());

        var endpoint = EndpointOf(app, "/profile");
        endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Should().Equal("GET");
        endpoint.Metadata.GetRequiredMetadata<AuthorizationPolicy>().Requirements.Should().ContainSingle()
            .Which.Should().BeOfType<DenyAnonymousAuthorizationRequirement>();
    }

    [Fact]
    public void MapYafPut_DerivesThePermissionOfItsRequest()
    {
        using var app = BuildApp();

        app.MapYafPut<RenameSessionCommand>("/sessions/rename", static () => TypedResults.Ok());

        var endpoint = EndpointOf(app, "/sessions/rename");
        endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Should().Equal("PUT");
        endpoint.Metadata.GetRequiredMetadata<RequirePermissionAttribute>().Should().BeEquivalentTo(new { Feature = "sessions", Permission = "rename" });
    }

    [Fact]
    public void MapYafPatch_DerivesThePermissionOfItsRequest()
    {
        using var app = BuildApp();

        app.MapYafPatch<RenameSessionCommand>("/sessions/title", static () => TypedResults.Ok());

        var endpoint = EndpointOf(app, "/sessions/title");
        endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Should().Equal("PATCH");
        endpoint.Metadata.GetRequiredMetadata<RequirePermissionAttribute>().Should().BeEquivalentTo(new { Feature = "sessions", Permission = "rename" });
    }

    [Fact]
    public void MapYafDelete_DerivesTheMarkerOfItsRequest()
    {
        using var app = BuildApp();

        app.MapYafDelete<DeclineInvitationCommand>("/invitation", static () => TypedResults.Ok());

        var endpoint = EndpointOf(app, "/invitation");
        endpoint.Metadata.GetRequiredMetadata<IHttpMethodMetadata>().HttpMethods.Should().Equal("DELETE");
        endpoint.Metadata.GetMetadata<IAllowAnonymous>().Should().NotBeNull();
    }

    [Fact]
    public void MapYafPost_RequestWithoutAMarker_Throws()
    {
        using var app = BuildApp();

        var map = () => app.MapYafPost<UndeclaredCommand>("/undeclared", static () => TypedResults.Ok());

        map.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(UndeclaredCommand)}*");
    }

    [Fact]
    public async Task MapYafGroup_DeniesAnEndpointWithoutADeclaration()
    {
        using var app = BuildApp();

        app.MapYafGroup("/sessions").MapGet("/undeclared", static () => TypedResults.Ok());

        (await AuthorizeAsync(app, "/sessions/undeclared")).Should().BeFalse();
    }

    [Fact]
    public async Task MapYafGroup_LetsAnEndpointWithADerivedPermissionThrough()
    {
        using var app = BuildApp();

        app.MapYafGroup("/sessions").MapYafPost<DeleteSessionCommand>("/delete", static () => TypedResults.Ok());

        (await AuthorizeAsync(app, "/sessions/delete")).Should().BeTrue();
    }

    [Fact]
    public async Task MapYafGroup_LetsAUserScopedEndpointThrough()
    {
        using var app = BuildApp();

        app.MapYafGroup("/sessions").MapYafGet<ProfileQuery>("/mine", static () => TypedResults.Ok());

        (await AuthorizeAsync(app, "/sessions/mine")).Should().BeTrue();
    }

    [Fact]
    public async Task MapYafGroup_LetsAnEndpointThatRequiresAuthorizationThrough()
    {
        using var app = BuildApp();

        app.MapYafGroup("/sessions").MapGet("/count", static () => TypedResults.Ok()).RequireAuthorization();

        (await AuthorizeAsync(app, "/sessions/count")).Should().BeTrue();
    }

    [Fact]
    public void MapYafGroup_TagsWithThePrefix()
    {
        using var app = BuildApp();

        app.MapYafGroup("/api/conference-sessions").MapYafGet<ProfileQuery>("/mine", static () => TypedResults.Ok());

        EndpointOf(app, "/api/conference-sessions/mine").Metadata.GetRequiredMetadata<ITagsMetadata>().Tags.Should().Equal("conference-sessions");
    }

    private static WebApplication BuildApp()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Services.AddAuthorization();
        return builder.Build();
    }

    private static RouteEndpoint EndpointOf(IEndpointRouteBuilder routes, string pattern) =>
        routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == pattern);

    // Evaluates the group's policy, the one AuthorizationPolicy of the endpoint that the group put first, for an authenticated caller on
    // the endpoint, as the authorization middleware passes it: with the HttpContext as the resource.
    private static async Task<bool> AuthorizeAsync(WebApplication app, string pattern)
    {
        var endpoint = EndpointOf(app, pattern);
        var http = new DefaultHttpContext { RequestServices = app.Services };
        http.SetEndpoint(endpoint);
        var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "user-0001")], authenticationType: "Bearer"));

        var result = await app.Services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(caller, http, endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>()[0]).ConfigureAwait(false);

        return result.Succeeded;
    }

    private abstract class SessionCapabilities : ICapabilityCatalog
    {
        public static readonly Feature Sessions = Feature.Define("sessions", Permission.Define("delete"), Permission.Define("rename"));
    }

    [RequiresPermission("sessions", "delete")]
    private abstract record DeleteSessionCommand : ICommand<Result>;

    [RequiresPermission("sessions", "rename")]
    private abstract record RenameSessionCommand : ICommand<Result>;

    [UserScoped]
    private abstract record ProfileQuery : IQuery<Result>;

    [AllowAnonymousRequest]
    private abstract record DeclineInvitationCommand : ICommand<Result>;

    private abstract record UndeclaredCommand : ICommand<Result>;
}
