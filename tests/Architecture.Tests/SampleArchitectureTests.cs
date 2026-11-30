using YAF.Testing;
using ReflectionAssembly = System.Reflection.Assembly;

namespace Architecture.Tests;

// The rules of 15 §4 applied to the reference sample, and 15 §8 item 3: its domain and application tests reference only YAF.Testing
// (specs/0013-thin-slice/plan.md#T83).
public sealed class SampleArchitectureTests
{
    // The Catalog service's layers and its test assemblies.
    private static readonly string[] s_catalog =
    [
        "Catalog.Domain", "Catalog.Application", "Catalog.Infrastructure", "Catalog.Api", "Catalog.Domain.Tests", "Catalog.Application.Tests",
        "Catalog.Api.IntegrationTests",
    ];

    [Fact]
    public void Catalog_FollowsTheYafRules()
    {
        var rules = YafArchitectureRules.For([.. s_catalog.Select(ReflectionAssembly.Load)]);

        rules.Check();
    }

    [Fact]
    public void CatalogDomainTests_ReferenceOnlyYafTesting()
    {
        var references = ReflectionAssembly.Load("Catalog.Domain.Tests").GetReferencedAssemblies().Select(name => name.Name!);

        references.Should().Contain("YAF.Testing").And.NotContain(name => IsBannedFromUnitTests(name));
    }

    [Fact]
    public void CatalogApplicationTests_ReferenceOnlyYafTesting()
    {
        var references = ReflectionAssembly.Load("Catalog.Application.Tests").GetReferencedAssemblies().Select(name => name.Name!);

        references.Should().Contain("YAF.Testing").And.NotContain(name => IsBannedFromUnitTests(name));
    }

    // 15 §4 item 9 and §8 item 3: a domain or application test project references no YAF.Testing.Integration, ASP.NET Core or EF Core.
    private static bool IsBannedFromUnitTests(string name) =>
        name == "YAF.Testing.Integration"
        || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal);
}
