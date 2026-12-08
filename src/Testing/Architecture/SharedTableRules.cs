using ArchUnitNET.Domain;
using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing.Architecture;

/// <summary>
/// The list for review of <c>05</c> §4: every class marked <c>[SharedAcrossTenants("reason")]</c>, whose table has no tenant, with its reason.
/// The attribute is matched by its full name, so that this package needs no reference to <c>YAF.Persistence.EfCore</c>. A class that declares
/// <c>ProtectedData = true</c> (plan 0024, Q7 (a)) is shown with <c>(protected data)</c> after its reason.
/// </summary>
internal static class SharedTableRules
{
    private const string Marker = "YAF.Persistence.EfCore.SharedAcrossTenantsAttribute";

    /// <summary>Lists the marked classes as <c>{full name}: {reason}</c>, with <c> (protected data)</c> for a declaring class, ordered by name.</summary>
    public static IEnumerable<string> SharedTables(ArchUnitArchitecture architecture) =>
        from type in architecture.Classes.OrderBy(type => type.FullName, StringComparer.Ordinal)
        from instance in type.AttributeInstances
        where instance.Type.FullName == Marker
        let declared = instance.AttributeArguments.OfType<AttributeNamedArgument>().Any(argument => argument.Name == "ProtectedData" && argument.Value is true)
        select $"{type.FullName}: {instance.AttributeArguments.FirstOrDefault()?.Value}{(declared ? " (protected data)" : string.Empty)}";
}
