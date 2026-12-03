using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing.Architecture;

/// <summary>
/// The list for review of <c>05</c> §4: every class marked <c>[SharedAcrossTenants("reason")]</c>, whose table has no tenant, with its reason.
/// The attribute is matched by its full name, so that this package needs no reference to <c>YAF.Persistence.EfCore</c>.
/// </summary>
internal static class SharedTableRules
{
    private const string Marker = "YAF.Persistence.EfCore.SharedAcrossTenantsAttribute";

    /// <summary>Lists the marked classes as <c>{full name}: {reason}</c>, ordered by name.</summary>
    public static IEnumerable<string> SharedTables(ArchUnitArchitecture architecture) =>
        from type in architecture.Classes.OrderBy(type => type.FullName, StringComparer.Ordinal)
        from instance in type.AttributeInstances
        where instance.Type.FullName == Marker
        select $"{type.FullName}: {instance.AttributeArguments.FirstOrDefault()?.Value}";
}
