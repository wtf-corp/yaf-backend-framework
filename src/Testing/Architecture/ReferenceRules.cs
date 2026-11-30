using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;
using ArchUnitAssembly = ArchUnitNET.Domain.Assembly;

namespace YAF.Testing.Architecture;

/// <summary>
/// The rules of <c>15</c> §4 about the references a compiled assembly records: 1 (layers), 2 (domain assemblies) and 9 (<c>YAF.Testing</c>
/// outside tests). Each returns its violations as text, ordered by assembly and reference name. The layer of an assembly, and of a
/// referenced one, is the last part of its name (<c>&lt;Context&gt;.&lt;Layer&gt;</c>, <c>16</c> §2).
/// </summary>
internal static class ReferenceRules
{
    // The layers of rule 1, from the inside out; Api is the last.
    private static readonly string[] s_layers = ["Domain", "Application", "Infrastructure", "Api"];

    /// <summary>Rule 1: a layer references only inner layers and its own, and no assembly with a layer references an Api assembly.</summary>
    public static IEnumerable<string> LayerReferences(ArchUnitArchitecture architecture) =>
        from assembly in Ordered(architecture)
        let layer = LayerOf(assembly.Name)
        where layer >= 0
        from reference in assembly.ReferencedAssemblyNames.Order(StringComparer.Ordinal)
        let referencedLayer = LayerOf(reference)
        where referencedLayer > layer || referencedLayer == s_layers.Length - 1
        select $"{assembly.Name} ({s_layers[layer]}) references {reference} ({s_layers[referencedLayer]}): "
            + "a layer references only inner layers and its own, and no assembly references an Api assembly.";

    /// <summary>Rule 2: a domain assembly references only <c>YAF.Core</c>, <c>YAF.Domain</c> and <c>System.*</c>.</summary>
    public static IEnumerable<string> DomainReferences(ArchUnitArchitecture architecture) =>
        from assembly in Ordered(architecture)
        where LayerOf(assembly.Name) == 0
        from reference in assembly.ReferencedAssemblyNames.Order(StringComparer.Ordinal)
        where !reference.StartsWith("System.", StringComparison.Ordinal) && reference is not ("YAF.Core" or "YAF.Domain")
        select $"{assembly.Name} references {reference}: a Domain assembly references only YAF.Core, YAF.Domain and System.* assemblies.";

    /// <summary>Rule 9: only a test assembly, whose name ends in <c>Tests</c>, references <c>YAF.Testing</c> or <c>YAF.Testing.*</c>.</summary>
    public static IEnumerable<string> TestingReferences(ArchUnitArchitecture architecture) =>
        from assembly in Ordered(architecture)
        where !assembly.Name.EndsWith("Tests", StringComparison.Ordinal)
        from reference in assembly.ReferencedAssemblyNames.Order(StringComparer.Ordinal)
        where reference == "YAF.Testing" || reference.StartsWith("YAF.Testing.", StringComparison.Ordinal)
        select $"{assembly.Name} references {reference}: only a test assembly, whose name ends in Tests, references a YAF.Testing package.";

    private static IEnumerable<ArchUnitAssembly> Ordered(ArchUnitArchitecture architecture) =>
        architecture.Assemblies.OrderBy(assembly => assembly.Name, StringComparer.Ordinal);

    // The index of the layer in s_layers, or -1 when the last part of the name is no layer.
    private static int LayerOf(string assemblyName) =>
        Array.IndexOf(s_layers, assemblyName[(assemblyName.LastIndexOf('.', StringComparison.Ordinal) + 1)..]);
}
