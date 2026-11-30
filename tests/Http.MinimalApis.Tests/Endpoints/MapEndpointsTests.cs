using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using YAF.Core.Results;
using YAF.Http.MinimalApis;

namespace Http.MinimalApis.Tests.Endpoints;

public sealed class MapEndpointsTests
{
    [Fact]
    public void MapEndpoints_CallsTheAssemblysRegistry()
    {
        using var app = BuildApp();

        app.MapEndpoints<MapEndpointsTests>();

        RoutesOf(app).Should().Equal(HandWrittenEndpointRegistry.Route);
    }

    [Fact]
    public void MapEndpoints_SameAssemblyTwice_MapsOnce()
    {
        using var once = BuildApp();
        new HandWrittenEndpointRegistry().Map(once);
        using var twice = BuildApp();

        twice.MapEndpoints<MapEndpointsTests>().MapEndpoints<MapEndpointsTests>();

        RoutesOf(twice).Should().Equal(RoutesOf(once));
    }

    [Fact]
    public void MapEndpoints_NoRegistry_ThrowsNamingTheAssembly()
    {
        using var app = BuildApp();

        var act = () => app.MapEndpoints<Result>();

        act.Should().Throw<InvalidOperationException>().WithMessage("*YAF.Core*YafEndpoints*");
    }

    private static WebApplication BuildApp() =>
        WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production }).Build();

    private static IEnumerable<string?> RoutesOf(IEndpointRouteBuilder routes) =>
        routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().Select(endpoint => endpoint.RoutePattern.RawText);
}
