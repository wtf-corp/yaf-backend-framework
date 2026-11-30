using System.Diagnostics.CodeAnalysis;

namespace YAF.Http.MinimalApis.Registration;

/// <summary>
/// Names the generated <see cref="IEndpointRegistry"/> of an assembly, so that
/// <see cref="EndpointRouteBuilderExtensions.MapEndpoints{TMarker}"/> maps its endpoints without scanning types.
/// </summary>
/// <remarks>
/// Emitted by the generator; do not apply it by hand. The registry must be a class with a public parameterless constructor; the reader
/// creates one instance of it.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [assembly: YafEndpoints(typeof(YAF.Generated.YafEndpointRegistry))]
/// </code>
/// </example>
/// <param name="registry">The type of the generated registry, which implements <see cref="IEndpointRegistry"/>.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class YafEndpointsAttribute(
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type registry) : Attribute
{
    /// <summary>Gets the type of the generated registry given to the constructor; trimming keeps its public parameterless constructor.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type Registry { get; } = registry;
}
