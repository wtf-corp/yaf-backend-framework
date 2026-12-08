using System.Reflection;
using System.Runtime.CompilerServices;

namespace Architecture.Tests;

// ADR-0041 decisions 1 and 2, "Enforcement": a YAF.* assembly grants its internals only to its own test project
// (YAF.<Name> → <Name>.Tests) or to a grantee on the allow-list below, and every grant on the list exists.
// The list is ADR-0041's table; a change to one is a change to the other (decision 4).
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
    ];

    [Fact]
    public void EveryGrant_IsTheOwnTestProjectOrOnTheAllowList()
    {
        var grants = Grants();

        grants.Should().NotBeEmpty();
        grants.Where(grant => grant.Grantee != OwnTestProject(grant.Package) && !s_allowList.Contains(grant))
            .Select(grant => $"{grant.Package} grants its internals to {grant.Grantee}, which is neither its own test project nor on ADR-0041's allow-list")
            .Should().BeEmpty();
    }

    [Fact]
    public void AllowList_HasNoStaleEntry()
    {
        var grants = Grants();

        s_allowList.Where(entry => !grants.Contains(entry))
            .Select(entry => $"ADR-0041 lists {entry.Package} → {entry.Grantee}, but {entry.Package} has no such InternalsVisibleTo")
            .Should().BeEmpty();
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
