using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace YAF.Samples.Conference.Catalog.Application.Tests;

// 05 §1, 16 §2: the Catalog service migrates its database with a worker project of its own, which the API does not host (plan 0018, T58).
// The application tests reference YAF.Testing only, so the test reads the migrator's project file instead of referencing it.
public sealed class MigratorProjectTests
{
    [Fact]
    public void Migrator_ReferencesInfrastructureAndNotTheApi()
    {
        var references = ProjectReferences("../../../src/Services/Catalog/Migrator/Catalog.Migrator.csproj");

        references.Should().Contain("Catalog.Infrastructure.csproj").And.NotContain("Catalog.Api.csproj");
    }

    private static IReadOnlyList<string> ProjectReferences(string relativePath, [CallerFilePath] string callerFilePath = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(callerFilePath)!, relativePath));
        return [.. XDocument.Load(path).Descendants("ProjectReference").Select(reference => Path.GetFileName((string)reference.Attribute("Include")!))];
    }
}
