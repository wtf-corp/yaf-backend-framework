using System.Diagnostics.CodeAnalysis;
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
        CreateRegistry(assembly, attribute.Registry).Map(routes);
        routes.DataSources.Add(new MappedEndpoints(assembly));
        return routes;
    }

    /// <summary>Creates the endpoint registry that the <see cref="YafEndpointsAttribute"/> of <paramref name="assembly"/> names.</summary>
    /// <param name="assembly">The assembly whose endpoints the registry maps.</param>
    /// <param name="registryType">The registry type the attribute names.</param>
    /// <returns>A new instance of <paramref name="registryType"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="registryType"/> is not an <see cref="IEndpointRegistry"/> with a public parameterless constructor.
    /// </exception>
    internal static IEndpointRegistry CreateRegistry(
        Assembly assembly, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type registryType)
    {
        if (!typeof(IEndpointRegistry).IsAssignableFrom(registryType) || registryType.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"The endpoint registry {registryType} named by assembly {assembly.GetName().Name} is not an IEndpointRegistry with a "
                + "public parameterless constructor.");
        }

        return (IEndpointRegistry)Activator.CreateInstance(registryType)!;
    }
}
