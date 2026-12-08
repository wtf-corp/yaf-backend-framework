using System.Reflection;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Testing.Tests.Architecture;

// 05 §4: the architecture rules list every class marked [SharedAcrossTenants] with its reason, for review. The test creates the fixtures,
// which also shows CA1812 that they are used.
public sealed class SharedTableRulesTests
{
    [Fact]
    public void Rules_ListTheSharedTablesWithReasons()
    {
        Type[] fixtures = [new CountryData().GetType(), new CurrencyData().GetType(), new RateData().GetType()];

        var shared = YafArchitectureRules.For(typeof(SharedTableRulesTests).Assembly).SharedTables();

        shared.Should().ContainInOrder(
            $"{fixtures[0].FullName}: The list of countries is the same for every tenant.",
            $"{fixtures[1].FullName}: test fixture");
        shared.Should().NotContain(line => line.StartsWith(fixtures[2].FullName!, StringComparison.Ordinal));
    }

    // Plan 0024 Q7 (a): a class that declares ProtectedData = true is listed with "protected data" after its reason; the others are not.
    [Fact]
    public void DeclaredClass_IsListedWithProtectedData()
    {
        Type[] fixtures = [new RateSourceData().GetType(), new CurrencyData().GetType()];

        var shared = YafArchitectureRules.For(typeof(SharedTableRulesTests).Assembly).SharedTables();

        shared.Should().Contain($"{fixtures[0].FullName}: Exchange rates are cached from another service. (protected data)")
            .And.Contain($"{fixtures[1].FullName}: test fixture");
    }

    // 05 §4, Q3 of plan 0019: an app's own architecture test calls SharedTables(), so the method is public.
    [Fact]
    public void SharedTables_IsPublic()
    {
        var method = typeof(YafArchitectureRuleSet).GetMethod(
            nameof(YafArchitectureRuleSet.SharedTables), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        method!.IsPublic.Should().BeTrue();
    }

    [SharedAcrossTenants("The list of countries is the same for every tenant.")]
    private sealed class CountryData;

    [SharedAcrossTenants("test fixture")]
    private sealed class CurrencyData;

    private sealed class RateData;

    [SharedAcrossTenants("Exchange rates are cached from another service.", ProtectedData = true)]
    private sealed class RateSourceData;
}
