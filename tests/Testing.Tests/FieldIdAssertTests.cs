using System.Reflection;
using Testing.Tests.Fixtures;
using YAF.Application.Security.Protection;
using YAF.Testing;

namespace Testing.Tests;

// The approval of the field ids of protected members (05 §6, logical field ids; 05 §11, protection 4). This assembly has two data classes
// with protected members: ShowcaseData (Contact, an EmailAddress) and ProtectedExhibitData, whose members are declared in the order Email,
// Telephone, AccessCode; Telephone was renamed from Phone and keeps the recorded id by a pin.
public sealed class FieldIdAssertTests : IDisposable
{
    // The ids recorded before Phone was renamed: the lines of fields.approved.txt next to this file.
    private const string Recorded =
        "ProtectedExhibit.IMemento.AccessCode\nProtectedExhibit.IMemento.Email\nProtectedExhibit.IMemento.Phone\nShowcase.IMemento.Contact\n";

    private static readonly Assembly[] s_assemblies = [typeof(ProtectedExhibitData).Assembly];

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("yaf-field-ids-");

    private string CallerFilePath => Path.Combine(_directory.FullName, "FieldIdTests.cs");

    private string ApprovedPath => Path.Combine(_directory.FullName, "fields.approved.txt");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void MatchesApproved_SameIds_Passes()
    {
        var act = () => FieldIdAssert.MatchesApproved(s_assemblies);

        act.Should().NotThrow();
    }

    [Fact]
    public void IdRemovedWithoutPin_FailsListingTheRemovedLine()
    {
        File.WriteAllText(ApprovedPath, Recorded + "ProtectedExhibit.IMemento.Fax\n");

        var act = () => FieldIdAssert.MatchesApproved(s_assemblies, "fields", CallerFilePath);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("- ProtectedExhibit.IMemento.Fax");
    }

    [Fact]
    public void RenamedMemberWithPin_Passes()
    {
        File.WriteAllText(ApprovedPath, Recorded);

        var act = () => FieldIdAssert.MatchesApproved(s_assemblies, "fields", CallerFilePath);

        act.Should().NotThrow();
    }

    [Fact]
    public void OneLinePerFieldOrderedById()
    {
        IProtectedData data = new ProtectedExhibitData();

        var text = FieldIdAssert.Render(data.ProtectedFields);

        text.Should().Be("ProtectedExhibit.IMemento.AccessCode\nProtectedExhibit.IMemento.Email\nProtectedExhibit.IMemento.Phone\n");
    }
}
