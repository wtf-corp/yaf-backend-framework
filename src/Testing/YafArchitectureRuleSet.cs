using YAF.Testing.Architecture;
using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing;

/// <summary>
/// The architecture rules of YAF over a set of assemblies, created by <see cref="YafArchitectureRules.For"/>. It checks that layers
/// reference only inner layers and nothing references an Api assembly, that domain assemblies reference only <c>YAF.Core</c>,
/// <c>YAF.Domain</c> and <c>System.*</c>, and that only test assemblies reference a <c>YAF.Testing</c> package.
/// </summary>
/// <remarks>
/// A layer is the last part of an assembly's name: <c>.Domain</c>, <c>.Application</c>, <c>.Infrastructure</c> or <c>.Api</c>, from the
/// inside out. A test assembly's name ends in <c>Tests</c>. Only references the compiled assembly records count: those whose types it uses.
/// </remarks>
public sealed class YafArchitectureRuleSet
{
    private readonly ArchUnitArchitecture _architecture;

    internal YafArchitectureRuleSet(ArchUnitArchitecture architecture)
    {
        _architecture = architecture;
    }

    /// <summary>Asserts that the assemblies break no rule of the set.</summary>
    /// <exception cref="YafAssertionException">A rule is broken: the message lists every violation, one per line, as <see cref="Violations"/>
    /// returns them.</exception>
    public void Check()
    {
        var violations = Violations();
        if (violations.Count > 0)
        {
            throw new YafAssertionException($"Architecture rule violations ({violations.Count}):\n" + string.Join('\n', violations));
        }
    }

    /// <summary>Lists what breaks the rules of the set, without failing.</summary>
    /// <returns>One line per violation, naming the assembly, the reference and the rule, ordered by rule, then by assembly and reference
    /// name; empty when the assemblies keep every rule.</returns>
    public IReadOnlyList<string> Violations() =>
    [
        .. ReferenceRules.LayerReferences(_architecture),
        .. ReferenceRules.DomainReferences(_architecture),
        .. ReferenceRules.TestingReferences(_architecture),
    ];
}
