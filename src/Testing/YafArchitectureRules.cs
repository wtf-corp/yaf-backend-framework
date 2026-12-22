using System.Reflection;
using ArchUnitNET.Loader;

namespace YAF.Testing;

/// <summary>
/// The ready-made architecture rules of YAF (<c>15</c> §4), which an app runs over its own assemblies in an architecture test, as YAF runs
/// them over the reference sample.
/// </summary>
/// <example>
/// <code>
/// [Fact]
/// public void Assemblies_KeepTheArchitectureRules() =>
///     YafArchitectureRules.For(typeof(Session).Assembly, typeof(CreateSessionCommand).Assembly, typeof(CatalogDbContext).Assembly).Check();
/// </code>
/// </example>
public static class YafArchitectureRules
{
    /// <summary>Creates the rule set over <paramref name="assemblies"/>, read from their files.</summary>
    /// <param name="assemblies">The assemblies to check: an app's layers and its test assemblies. Each must be loaded from a file; an assembly
    /// given twice is read once.</param>
    /// <returns>The rule set; call <see cref="YafArchitectureRuleSet.Check"/> to assert or <see cref="YafArchitectureRuleSet.Violations"/>
    /// to list what breaks the rules.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="assemblies"/> is empty, so a check would pass without checking anything.</exception>
    public static YafArchitectureRuleSet For(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0)
        {
            throw new ArgumentException("Pass at least one assembly to check.", nameof(assemblies));
        }

        // ArchUnitNET caches an architecture by the names of its modules alone, so two sets of assemblies with the same names would share
        // the first one's references.
        return new YafArchitectureRuleSet(new ArchLoader().WithoutArchitectureCache().LoadAssemblies(assemblies).Build(), [.. assemblies]);
    }
}
