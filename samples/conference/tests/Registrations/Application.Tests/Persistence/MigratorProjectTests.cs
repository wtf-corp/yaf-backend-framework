using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Persistence;

// 05 §9, 16 §2: the Registrations service migrates its database with a worker project of its own, which the API does not host (plan 0027,
// T60). The application tests reference YAF.Testing only, so the test reads the migrator's project file instead of referencing it.
public sealed class MigratorProjectTests
{
    [Fact]
    public void Migrator_ReferencesTheInfrastructureAndNoApi()
    {
        var references = ProjectReferences("../../../../src/Services/Registrations/Migrator/Registrations.Migrator.csproj");

        references.Should().Contain("Registrations.Infrastructure.csproj").And.NotContain("Registrations.Api.csproj");
    }

    private static IReadOnlyList<string> ProjectReferences(string relativePath, [CallerFilePath] string callerFilePath = "")
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(callerFilePath)!, relativePath));
        return [.. XDocument.Load(path).Descendants("ProjectReference").Select(reference => Path.GetFileName((string)reference.Attribute("Include")!))];
    }
}
