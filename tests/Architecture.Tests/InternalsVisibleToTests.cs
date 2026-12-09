using System.Reflection;
using System.Runtime.CompilerServices;

namespace Architecture.Tests;

// ADR-0041 decisions 1 and 2, "Enforcement": a YAF.* assembly grants its internals only to its own test project
// (YAF.<Name> → <Name>.Tests) or to a grantee on the allow-list below, and every grant on the list exists.
// The list is ADR-0041's table with the rows ADR-0042 adds; a change to one is a change to the other (ADR-0041, decision 4).
public sealed class InternalsVisibleToTests
{
    private static readonly (string Package, string Grantee)[] s_allowList =
    [
        ("YAF.Application", "YAF.Testing.Integration"),
        ("YAF.Application", "YAF.Http"),
        ("YAF.Application", "YAF.Persistence.EfCore"),
        ("YAF.Application", "YAF.Persistence.EfCore.PostgreSql"),
        ("YAF.Application", "Infrastructure.Tests"),
        ("YAF.Persistence.EfCore", "Persistence.EfCore.PostgreSql.Tests"),
        ("YAF.Http", "YAF.Testing.Integration"),
        ("YAF.Application", "YAF.Infrastructure"),
        ("YAF.Infrastructure", "YAF.Testing.Integration"),
    ];

    [Fact]
    public void EveryGrant_IsTheOwnTestProjectOrOnTheAllowList()
    {
        var grants = Grants();

        grants.Should().NotBeEmpty();
        grants.Where(grant => grant.Grantee != OwnTestProject(grant.Package) && !s_allowList.Contains(grant))
            .Select(grant => $"{grant.Package} grants its internals to {grant.Grantee}, which is neither its own test project nor on the allow-list of ADR-0041 and ADR-0042")
            .Should().BeEmpty();
    }

    [Fact]
    public void AllowList_HasNoStaleEntry()
    {
        var grants = Grants();

        s_allowList.Where(entry => !grants.Contains(entry))
            .Select(entry => $"The allow-list of ADR-0041 and ADR-0042 lists {entry.Package} → {entry.Grantee}, but {entry.Package} has no such InternalsVisibleTo")
            .Should().BeEmpty();
    }

    // The grant tests above read only the assemblies in this project's output: a package under src/ that
    // Architecture.Tests.csproj does not reference would be skipped without a sign (plan 0025, T7).
    [Fact]
    public void EveryPackageUnderSrc_IsRead()
    {
        var read = Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll")
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet();
        var src = Path.Combine(RepositoryRoot(), "src");
        var packages = Directory.EnumerateDirectories(src)
            .Select(Path.GetFileName)
            .Where(name => File.Exists(Path.Combine(src, name!, name + ".csproj")))
            .Select(name => "YAF." + name)
            .ToList();

        packages.Should().NotBeEmpty();
        packages.Where(package => !read.Contains(package))
            .Select(package => $"{package} (src/{package["YAF.".Length..]}) is not in this project's output, so its InternalsVisibleTo grants are not checked: add its project reference to Architecture.Tests.csproj")
            .Should().BeEmpty();
    }

    // The folder above this project's output that holds YAF.slnx.
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "YAF.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"No folder above {AppContext.BaseDirectory} holds YAF.slnx.");
    }

    private static string OwnTestProject(string package) => package["YAF.".Length..] + ".Tests";

    // The InternalsVisibleTo grants of each YAF.* assembly this project references, read from the assemblies in its output.
    private static List<(string Package, string Grantee)> Grants() =>
        Directory.EnumerateFiles(AppContext.BaseDirectory, "YAF.*.dll")
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
            .SelectMany(assembly => assembly.GetCustomAttributes<InternalsVisibleToAttribute>()
                .Select(attribute => (assembly.GetName().Name!, attribute.AssemblyName.Split(',')[0].Trim())))
            .ToList();
}
