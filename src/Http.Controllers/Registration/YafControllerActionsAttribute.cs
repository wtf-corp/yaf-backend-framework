using System.Diagnostics.CodeAnalysis;

namespace YAF.Http.Controllers.Registration;

/// <summary>
/// Names the generated <see cref="IActionRequestRegistry"/> of an assembly, so that
/// <see cref="YafControllerServiceCollectionExtensions.AddYafControllers"/> finds the request of each of its controller actions without
/// scanning types.
/// </summary>
/// <remarks>
/// Emitted by the generator; do not apply it by hand. The registry must be a class with a public parameterless constructor; the reader
/// creates one instance of it.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [assembly: YafControllerActions(typeof(YAF.Generated.YafControllerActionRegistry))]
/// </code>
/// </example>
/// <param name="registry">The type of the generated registry, which implements <see cref="IActionRequestRegistry"/>.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false, Inherited = false)]
public sealed class YafControllerActionsAttribute(
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type registry) : Attribute
{
    /// <summary>Gets the type of the generated registry given to the constructor; trimming keeps its public parameterless constructor.</summary>
    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)]
    public Type Registry { get; } = registry;
}
