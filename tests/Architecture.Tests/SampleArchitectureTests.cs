using System.Text.Json;
using YAF.Testing;
using ReflectionAssembly = System.Reflection.Assembly;

namespace Architecture.Tests;

// The rules of 15 §4 applied to the reference sample, and 15 §8 item 3: its domain and application tests reference only YAF.Testing
// (specs/0013-thin-slice/plan.md#T83). A contracts project references only YAF.Core (06 §2, specs/0027-messaging-core/plan.md#T55).
public sealed class SampleArchitectureTests
{
    // The Catalog service's layers and its test assemblies.
    private static readonly string[] s_catalog =
    [
        "Catalog.Domain", "Catalog.Application", "Catalog.Infrastructure", "Catalog.Api", "Catalog.Domain.Tests", "Catalog.Application.Tests",
        "Catalog.Api.IntegrationTests",
    ];

    // The Registrations service's layers and its test assemblies.
    private static readonly string[] s_registrations =
    [
        "Registrations.Domain", "Registrations.Application", "Registrations.Infrastructure", "Registrations.Api", "Registrations.Domain.Tests",
        "Registrations.Application.Tests", "Registrations.Api.IntegrationTests",
    ];

    [Fact]
    public void Catalog_FollowsTheYafRules()
    {
        var rules = YafArchitectureRules.For([.. s_catalog.Select(ReflectionAssembly.Load)]);

        rules.Check();
    }

    [Fact]
    public void Registrations_FollowsTheLayerRules()
    {
        var rules = YafArchitectureRules.For([.. s_registrations.Select(ReflectionAssembly.Load)]);

        rules.Check();
    }

    // Every shipped rule, the contract rules of ADR-0048 included, over a contracts project (specs/0036-typed-ids/plan.md#T10).
    [Theory]
    [InlineData("Conference.Contracts.Catalog")]
    [InlineData("Conference.Contracts.Registrations")]
    public void Contracts_KeepTheYafRules(string project)
    {
        var rules = YafArchitectureRules.For(ReflectionAssembly.Load(project));

        rules.Check();
    }

    // Read from the declared dependencies: the compiled assembly names another one only once it uses one of its types.
    [Theory]
    [InlineData("Conference.Contracts.Catalog")]
    [InlineData("Conference.Contracts.Registrations")]
    public void Contracts_ReferenceOnlyYafCore(string project)
    {
        var dependencies = DeclaredDependencies(project);

        dependencies.Should().Equal("YAF.Core");
    }

    // A framework reference, such as ASP.NET Core's, is no declared dependency, so the assemblies the compiled contracts use are read too.
    [Theory]
    [InlineData("Conference.Contracts.Catalog")]
    [InlineData("Conference.Contracts.Registrations")]
    public void Contracts_UseOnlyYafCoreAndSystemAssemblies(string project)
    {
        var references = ReflectionAssembly.Load(project).GetReferencedAssemblies().Select(name => name.Name!);

        references.Should().Contain("YAF.Core").And.OnlyContain(name => name == "YAF.Core" || name.StartsWith("System.", StringComparison.Ordinal));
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

    [Fact]
    public void RegistrationsDomainTests_ReferenceOnlyYafTesting()
    {
        var references = ReflectionAssembly.Load("Registrations.Domain.Tests").GetReferencedAssemblies().Select(name => name.Name!);

        references.Should().Contain("YAF.Testing").And.NotContain(name => IsBannedFromUnitTests(name));
    }

    [Fact]
    public void RegistrationsApplicationTests_ReferenceOnlyYafTesting()
    {
        var references = ReflectionAssembly.Load("Registrations.Application.Tests").GetReferencedAssemblies().Select(name => name.Name!);

        references.Should().Contain("YAF.Testing").And.NotContain(name => IsBannedFromUnitTests(name));
    }

    // The project and package dependencies the build declared for a project, from this test application's deps.json.
    private static List<string> DeclaredDependencies(string project)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Architecture.Tests.deps.json")));
        // A runtime identifier adds a target named "<framework>/<rid>"; the one without it lists every library.
        var target = document.RootElement.GetProperty("targets").EnumerateObject().Single(property => !property.Name.Contains('/', StringComparison.Ordinal)).Value;
        var entry = target.EnumerateObject().Single(property => property.Name.StartsWith(project + "/", StringComparison.Ordinal)).Value;

        return [.. entry.GetProperty("dependencies").EnumerateObject().Select(dependency => dependency.Name)];
    }

    // 15 §4 item 9 and §8 item 3: a domain or application test project references no YAF.Testing.Integration, ASP.NET Core or EF Core.
    private static bool IsBannedFromUnitTests(string name) =>
        name == "YAF.Testing.Integration"
        || name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal);
}
