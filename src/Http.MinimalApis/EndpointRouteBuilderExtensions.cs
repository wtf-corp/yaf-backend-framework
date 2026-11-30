using System.Reflection;
using Microsoft.AspNetCore.Routing;
using YAF.Http.MinimalApis.Registration;

namespace YAF.Http.MinimalApis;

/// <summary>Maps the minimal API endpoints of a YAF service.</summary>
public static class EndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps every <see cref="IEndpoint"/> of the assembly that declares <typeparamref name="TMarker"/>, through the registry the generator
    /// names in its <see cref="YafEndpointsAttribute"/>. No types are scanned. Mapping the same assembly on the same route builder again
    /// does nothing.
    /// </summary>
    /// <remarks>
    /// Call <see cref="YafHttpExtensions.UseYafHttp"/> first, so that its exception handler encloses the endpoints.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var app = builder.Build();
    /// app.UseYafHttp();
    /// app.MapEndpoints&lt;Program&gt;();
    /// app.Run();
    /// </code>
    /// </example>
    /// <typeparam name="TMarker">Any type of the assembly whose endpoints are mapped, usually <c>Program</c>.</typeparam>
    /// <param name="routes">The application or the route group the endpoints are added to.</param>
    /// <returns>The same route builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// The assembly carries no <see cref="YafEndpointsAttribute"/> (it implements no <see cref="IEndpoint"/>, or does not reference the YAF
    /// analyzers), or the type it names is not an <see cref="IEndpointRegistry"/> with a public parameterless constructor.
    /// </exception>
    public static IEndpointRouteBuilder MapEndpoints<TMarker>(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var assembly = typeof(TMarker).Assembly;
        if (routes.DataSources.OfType<MappedEndpoints>().Any(mapped => mapped.Assembly == assembly))
        {
            return routes;
        }

        var attribute = assembly.GetCustomAttribute<YafEndpointsAttribute>()
            ?? throw new InvalidOperationException(
                $"Assembly {assembly.GetName().Name} has no [assembly: YafEndpoints(...)] attribute. The endpoint registry generator emits it "
                + "in an assembly that implements IEndpoint and references the YAF analyzers (through the YAF.Core package).");
        if (Activator.CreateInstance(attribute.Registry) is not IEndpointRegistry registry)
        {
            throw new InvalidOperationException(
                $"The endpoint registry {attribute.Registry} named by assembly {assembly.GetName().Name} does not implement IEndpointRegistry.");
        }

        registry.Map(routes);
        routes.DataSources.Add(new MappedEndpoints(assembly));
        return routes;
    }
}
