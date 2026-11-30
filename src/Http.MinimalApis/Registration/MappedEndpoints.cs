using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace YAF.Http.MinimalApis.Registration;

/// <summary>
/// Records on a route builder that <see cref="EndpointRouteBuilderExtensions.MapEndpoints{TMarker}"/> has mapped the endpoints of
/// <see cref="Assembly"/>, so that a second call maps nothing. A route builder keeps nothing but its data sources, so the record is one,
/// without endpoints.
/// </summary>
/// <param name="assembly">The assembly whose endpoints were mapped.</param>
internal sealed class MappedEndpoints(Assembly assembly) : EndpointDataSource
{
    public Assembly Assembly { get; } = assembly;

    public override IReadOnlyList<Endpoint> Endpoints => [];

    public override IChangeToken GetChangeToken() => NullChangeToken.Singleton;
}
