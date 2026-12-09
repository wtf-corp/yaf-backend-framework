using System.Reflection;
using System.Runtime.CompilerServices;
using Testing.Tests.Fixtures;
using YAF.Core.Messaging;
using YAF.Testing;

namespace Testing.Tests;

// The approval of integration event contracts (06 §2, amended; specs/0027-messaging-core/plan.md, Q6). This assembly holds four contracts:
// ExhibitBookedV1 and ExhibitClosedV2 in Fixtures/, and the two booth events of RecordingIntegrationEventPublisherTests. Their approved
// file is Fixtures/fixture-contracts.approved.txt, named so that the factory's delta check, which reads contracts.approved.txt, skips it.
public sealed class ContractAssertTests : IDisposable
{
    private static readonly Assembly[] s_assemblies = [typeof(ExhibitBookedV1).Assembly];

    // The two fixture contracts, closed before booked; creating them also shows CA1812 that they are used.
    private static readonly Type[] s_contracts =
    [
        new ExhibitClosedV2(default, "withdrawn", Note: null, DateTimeOffset.UnixEpoch).GetType(),
        new ExhibitBookedV1(default, "Hall 1", 12, OpensAt: null, SyntheticData.Email(1)).GetType(),
    ];

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("yaf-contracts-");

    private string CallerFilePath => Path.Combine(_directory.FullName, "ContractTests.cs");

    private string ApprovedPath => Path.Combine(_directory.FullName, "contracts.approved.txt");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void MatchesApproved_WritesOneLinePerMemberOrderedByWireNameAndMember()
    {
        var text = ContractAssert.Render(s_contracts);
        var act = () => ContractAssert.MatchesApproved(s_assemblies, "fixture-contracts", InFixturesFolder());

        text.Should().Be(
            "testing.exhibit-booked.v1 | bookingId | string(uuid) | required | unclassified\n"
            + "testing.exhibit-booked.v1 | capacity | integer(int32) | required | unclassified\n"
            + "testing.exhibit-booked.v1 | contactEmail | string | required | Personal(Contact)\n"
            + "testing.exhibit-booked.v1 | opensAt | string(date-time) | optional | unclassified\n"
            + "testing.exhibit-booked.v1 | title | string | required | Public\n"
            + "testing.exhibit-closed.v2 | bookingId | string(uuid) | required | unclassified\n"
            + "testing.exhibit-closed.v2 | closed | string(date-time) | required | unclassified\n"
            + "testing.exhibit-closed.v2 | note | string | optional | Internal\n"
            + "testing.exhibit-closed.v2 | reason | string | required | Internal\n");
        act.Should().NotThrow();
    }

    [Fact]
    public void ChangedMemberType_FailsListingTheLine()
    {
        File.WriteAllText(ApprovedPath, Approved().Replace("| capacity | integer(int32) |", "| capacity | integer(int64) |", StringComparison.Ordinal));

        var act = () => ContractAssert.MatchesApproved(s_assemblies, "contracts", CallerFilePath);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("- testing.exhibit-booked.v1 | capacity | integer(int64) | required | unclassified")
            .And.Contain("+ testing.exhibit-booked.v1 | capacity | integer(int32) | required | unclassified");
    }

    [Fact]
    public void RemovedMember_Fails()
    {
        File.WriteAllText(ApprovedPath, Approved() + "testing.exhibit-closed.v2 | venue | string | required | Public\n");

        var act = () => ContractAssert.MatchesApproved(s_assemblies, "contracts", CallerFilePath);

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("- testing.exhibit-closed.v2 | venue | string | required | Public");
    }

    [Fact]
    public void AddedOptionalMember_FailsUntilApproved()
    {
        const string Added = "testing.exhibit-booked.v1 | opensAt | string(date-time) | optional | unclassified";
        File.WriteAllText(ApprovedPath, Approved().Replace(Added + "\n", string.Empty, StringComparison.Ordinal));

        var before = () => ContractAssert.MatchesApproved(s_assemblies, "contracts", CallerFilePath);
        var after = () => ContractAssert.MatchesApproved(s_assemblies, "contracts", CallerFilePath);

        before.Should().Throw<YafAssertionException>().Which.Message.Should().Contain("+ " + Added);
        File.Move(Path.Combine(_directory.FullName, "contracts.received.txt"), ApprovedPath, overwrite: true);
        after.Should().NotThrow();
    }

    [Fact]
    public void TypeWithoutTheAttribute_IsNotListed()
    {
        var text = ContractAssert.Render([new Unmarked("Hall 1").GetType(), typeof(ExhibitClosedV2)]);

        text.Should().NotContain("hall").And.StartWith("testing.exhibit-closed.v2 | bookingId |");
    }

    [Fact]
    public void Classification_IsOnTheLine()
    {
        var text = ContractAssert.Render([typeof(ExhibitBookedV1)]);

        text.Should().Contain("testing.exhibit-booked.v1 | contactEmail | string | required | Personal(Contact)\n")
            .And.Contain("testing.exhibit-booked.v1 | title | string | required | Public\n")
            .And.Contain("testing.exhibit-booked.v1 | capacity | integer(int32) | required | unclassified\n");
    }

    [Fact]
    public void NullableMember_IsOptional()
    {
        var text = ContractAssert.Render([typeof(ExhibitBookedV1), typeof(ExhibitClosedV2)]);

        text.Should().Contain("testing.exhibit-booked.v1 | opensAt | string(date-time) | optional | unclassified\n")
            .And.Contain("testing.exhibit-closed.v2 | note | string | optional | Internal\n")
            .And.Contain("testing.exhibit-closed.v2 | reason | string | required | Internal\n");
    }

    private static string Approved() =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(InFixturesFolder())!, "fixture-contracts.approved.txt"));

    private static string InFixturesFolder([CallerFilePath] string callerFilePath = "") =>
        Path.Combine(Path.GetDirectoryName(callerFilePath)!, "Fixtures", Path.GetFileName(callerFilePath));

    // An integration event without [IntegrationEvent]: it has no wire name, so it is no contract.
    private sealed record Unmarked(string Hall) : IIntegrationEvent;
}
