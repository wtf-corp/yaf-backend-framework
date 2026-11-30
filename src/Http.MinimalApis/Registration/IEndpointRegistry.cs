using Microsoft.AspNetCore.Routing;

namespace YAF.Http.MinimalApis.Registration;

/// <summary>The endpoints of one assembly: a call of <see cref="IEndpoint.Map"/> for each class of the assembly that implements it.</summary>
/// <remarks>
/// Emitted by the generator; do not implement. The assembly names its registry in <see cref="YafEndpointsAttribute"/>, and
/// <see cref="EndpointRouteBuilderExtensions.MapEndpoints{TMarker}"/> creates it and calls <see cref="Map"/>.
/// </remarks>
public interface IEndpointRegistry
{
    /// <summary>Maps every endpoint of the assembly on <paramref name="routes"/>.</summary>
    /// <param name="routes">The application or the route group the endpoints are added to.</param>
    void Map(IEndpointRouteBuilder routes);
}
