using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using YAF.Http.MinimalApis.Registration;

[assembly: YafEndpoints(typeof(Http.MinimalApis.Tests.Endpoints.HandWrittenEndpointRegistry))]

namespace Http.MinimalApis.Tests.Endpoints;

/// <summary>
/// A hand-written stand-in for the registry the generator emits, named by this assembly's <see cref="YafEndpointsAttribute"/>. It maps
/// one route. No class of this assembly implements <c>IEndpoint</c>, so the generator emits no second attribute here.
/// </summary>
internal sealed class HandWrittenEndpointRegistry : IEndpointRegistry
{
    public const string Route = "/ping";

    public void Map(IEndpointRouteBuilder routes) => routes.MapGet(Route, static () => "pong");
}
