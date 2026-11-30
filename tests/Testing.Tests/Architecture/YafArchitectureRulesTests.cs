using System.Reflection;
using YAF.Testing;

namespace Testing.Tests.Architecture;

// The reference rules of 15 §4 (rules 1, 2 and 9), over assemblies whose layer is the last part of their name.
public sealed class YafArchitectureRulesTests : IDisposable
{
    private const string LayerRule = "a layer references only inner layers and its own, and no assembly references an Api assembly.";
    private const string DomainRule = "a Domain assembly references only YAF.Core, YAF.Domain and System.* assemblies.";
    private const string TestingRule = "only a test assembly, whose name ends in Tests, references a YAF.Testing package.";

    private readonly FixtureAssemblies _fixtures = new();

    public void Dispose() => _fixtures.Dispose();

    [Fact]
    public void DomainReferencesApplication_IsAViolation()
    {
        Assembly[] assemblies =
            [_fixtures.Write("Acme.Domain", "System.Runtime", "Acme.Application"), _fixtures.Write("Acme.Application", "System.Runtime")];

        var violations = YafArchitectureRules.For(assemblies).Violations();

        violations.Should().Contain($"Acme.Domain (Domain) references Acme.Application (Application): {LayerRule}");
    }

    [Theory]
    [InlineData("Acme.Application", "Application", "Acme.Infrastructure", "Infrastructure")]
    [InlineData("Acme.Infrastructure", "Infrastructure", "Acme.Api", "Api")]
    [InlineData("Acme.Api", "Api", "Other.Api", "Api")]
    public void OuterLayerReference_IsAViolation(string name, string layer, string reference, string referencedLayer)
    {
        var assembly = _fixtures.Write(name, "System.Runtime", reference);

        var violations = YafArchitectureRules.For(assembly).Violations();

        violations.Should().Contain($"{name} ({layer}) references {reference} ({referencedLayer}): {LayerRule}");
    }

    [Fact]
    public void DomainReferencesAVendorPackage_IsAViolation()
    {
        var domain = _fixtures.Write("Acme.Domain", "System.Runtime", "YAF.Core", "YAF.Domain", "Vendor.Sdk");

        var violations = YafArchitectureRules.For(domain).Violations();

        violations.Should().Equal($"Acme.Domain references Vendor.Sdk: {DomainRule}");
    }

    [Theory]
    [InlineData("YAF.Testing")]
    [InlineData("YAF.Testing.Integration")]
    public void NonTestReferencesTesting_IsAViolation(string testing)
    {
        var api = _fixtures.Write("Acme.Api", "System.Runtime", "Acme.Application", testing);

        var violations = YafArchitectureRules.For(api).Violations();

        violations.Should().Equal($"Acme.Api references {testing}: {TestingRule}");
    }

    [Fact]
    public void CleanAssemblies_Pass()
    {
        Assembly[] assemblies =
        [
            _fixtures.Write("Acme.Domain", "System.Runtime", "YAF.Core", "YAF.Domain"),
            _fixtures.Write("Acme.Application", "System.Runtime", "Acme.Domain", "YAF.Application", "YAF.Domain"),
            _fixtures.Write("Acme.Infrastructure", "System.Runtime", "Acme.Application", "Acme.Domain", "YAF.Infrastructure"),
            _fixtures.Write("Acme.Api", "System.Runtime", "Acme.Application", "Acme.Infrastructure", "YAF.Http"),
            _fixtures.Write("Acme.Api.IntegrationTests", "System.Runtime", "Acme.Api", "YAF.Testing", "YAF.Testing.Integration"),
            Assembly.Load("YAF.Domain"),
            Assembly.Load("YAF.Application"),
        ];

        var act = () => YafArchitectureRules.For(assemblies).Check();

        act.Should().NotThrow();
    }

    [Fact]
    public void Check_ListsEveryViolation()
    {
        Assembly[] assemblies =
        [
            _fixtures.Write("Acme.Domain", "System.Runtime", "Vendor.Sdk"),
            _fixtures.Write("Acme.Application", "System.Runtime", "Acme.Infrastructure"),
            _fixtures.Write("Acme.Infrastructure", "System.Runtime", "YAF.Testing"),
        ];

        var act = () => YafArchitectureRules.For(assemblies).Check();

        act.Should().Throw<YafAssertionException>().Which.Message.Should().ContainAll(
            $"Acme.Application (Application) references Acme.Infrastructure (Infrastructure): {LayerRule}",
            $"Acme.Domain references Vendor.Sdk: {DomainRule}",
            $"Acme.Infrastructure references YAF.Testing: {TestingRule}");
    }

    [Fact]
    public void For_NoAssemblies_Throws()
    {
        var act = () => YafArchitectureRules.For();

        act.Should().Throw<ArgumentException>().WithParameterName("assemblies");
    }
}
