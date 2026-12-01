using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using YAF.Core.Results;
using YAF.Testing;

namespace Testing.Tests;

public sealed class ErrorCatalogAssertTests : IDisposable
{
    // The fixtures ErrorsAlpha and ErrorsBeta both declare dup.session.not_found. They are copied next to this assembly but are no
    // reference of it, so each test loads them into a collectible context of its own, which Dispose unloads.
    private readonly AssemblyLoadContext _fixtures = new("ErrorFixtures", isCollectible: true);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("yaf-error-catalog-");

    private string CallerFilePath => Path.Combine(_directory.FullName, "CatalogTests.cs");

    public void Dispose()
    {
        _fixtures.Unload();
        _directory.Delete(recursive: true);
    }

    [Fact]
    public void TwoAssembliesShareACode_FailsNamingBothTypes()
    {
        Assembly[] assemblies = [Fixture("ErrorsAlpha"), Fixture("ErrorsBeta")];

        var act = () => ErrorCatalogAssert.MatchesApproved(assemblies, "errors", CallerFilePath);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().ContainAll("dup.session.not_found", "ErrorsAlpha.Session+Errors", "ErrorsBeta.Session+Errors");
        File.Exists(Path.Combine(_directory.FullName, "errors.received.txt")).Should().BeFalse();
    }

    [Fact]
    public void MatchesApproved_SameCatalogue_Passes()
    {
        Assembly[] assemblies = [Fixture("ErrorsAlpha")];

        var act = () => ErrorCatalogAssert.MatchesApproved(assemblies, "fixture-catalogue", InApprovalsFolder());

        act.Should().NotThrow();
    }

    [Fact]
    public void MatchesApproved_ChangedTemplate_FailsListingTheLine()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "errors.approved.txt"), "dup.session.not_found | NotFound | The session could not be found.\n");
        Assembly[] assemblies = [Fixture("ErrorsAlpha")];

        var act = () => ErrorCatalogAssert.MatchesApproved(assemblies, "errors", CallerFilePath);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("- dup.session.not_found | NotFound | The session could not be found.")
            .And.Contain("+ dup.session.not_found | NotFound | The session was not found.");
    }

    [Fact]
    public void Render_OrdersByCodeWithKindAndTemplate()
    {
        var text = ErrorCatalogAssert.Render([Errors.SessionFull, Errors.TitleRequired, Errors.NotFound]);

        text.Should().Be(
            "tests.error_catalog_assert_tests.not_found | NotFound | The session was not found.\n"
            + "tests.error_catalog_assert_tests.session_full | Conflict | Session has no free seats (capacity {Capacity}).\n"
            + "tests.error_catalog_assert_tests.title_required | Validation | A session needs a title.\n");
    }

    private Assembly Fixture(string name) => _fixtures.LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, $"{name}.dll"));

    // The approved file of the fixture catalogue lies in the Approvals folder, with the other approved file of this project.
    private static string InApprovalsFolder([CallerFilePath] string callerFilePath = "") =>
        Path.Combine(Path.GetDirectoryName(callerFilePath)!, "Approvals", Path.GetFileName(callerFilePath));

    internal abstract class Errors : IErrorCatalog
    {
        public static readonly ErrorDescriptor SessionFull = Error.Conflict("Session has no free seats (capacity {Capacity}).");

        public static readonly ErrorDescriptor NotFound = Error.NotFound("The session was not found.");

        public static readonly ErrorDescriptor TitleRequired = Error.Validation("A session needs a title.");
    }
}
