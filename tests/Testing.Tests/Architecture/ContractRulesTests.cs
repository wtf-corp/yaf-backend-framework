using Testing.Tests.Architecture.Contracts;
using Testing.Tests.Fixtures;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Testing;

namespace Testing.Tests.Architecture;

// The contract rules of ADR-0048 ("Enforcement") over this assembly, without YAF.Core: no integration event contract, nor a type nested in
// one, carries a typed id, and no type is both a job and a contract (owner's decision of 2026-12-21). The tests create the fixtures they
// name, which also shows CA1812 that the fixtures are used.
public sealed class ContractRulesTests : IDisposable
{
    private const string TypedIdRule = "carries a typed id: an integration event contract carries plain ids (ADR-0048).";
    private const string JobRule = "is both a job and an integration event contract: keep them separate types (ADR-0048).";

    // Reading this assembly takes a while, so the tests share one reading.
    private static readonly Lazy<IReadOnlyList<string>> s_violations =
        new(() => YafArchitectureRules.For(typeof(SpeakerInvited).Assembly).Violations());

    private readonly FixtureAssemblies _fixtures = new();

    public void Dispose() => _fixtures.Dispose();

    [Fact]
    public void ContractWithAYafCoreId_IsAViolation()
    {
        var contract = new SpeakerInvited(UserId.New());

        var violations = s_violations.Value;

        violations.Should().Contain($"{contract.GetType().FullName}.{nameof(SpeakerInvited.Speaker)} {TypedIdRule}");
    }

    [Fact]
    public void ContractWithANullableId_IsAViolation()
    {
        var contract = new HallOpened(null);

        var violations = s_violations.Value;

        violations.Should().Contain($"{contract.GetType().FullName}.{nameof(HallOpened.Tenant)} {TypedIdRule}");
    }

    [Fact]
    public void ContractWithAListOfIds_IsAViolation()
    {
        var contract = new PanelFormed([UserId.New()]);

        var violations = s_violations.Value;

        violations.Should().Contain($"{contract.GetType().FullName}.{nameof(PanelFormed.Panellists)} {TypedIdRule}");
    }

    [Fact]
    public void ContractWithAnIdOfItsOwnAssembly_IsAViolation()
    {
        var contract = new StandBooked(BookingId.New());

        var violations = s_violations.Value;

        violations.Should().Contain($"{contract.GetType().FullName}.{nameof(StandBooked.Booking)} {TypedIdRule}");
    }

    [Fact]
    public void ContractWithAnInheritedId_IsAViolation()
    {
        var contract = new BoothMoved(UserId.New(), "Hall 1");

        var violations = s_violations.Value;

        violations.Should().Contain($"{contract.GetType().FullName}.{nameof(BoothMoved.Exhibitor)} {TypedIdRule}");
    }

    [Fact]
    public void TypeNestedInAContractWithAnId_IsAViolation()
    {
        var slot = new ProgrammePublished.Slot(UserId.New(), "Room 1");
        var contract = new ProgrammePublished([slot]);

        var violations = s_violations.Value;

        violations.Should().Contain($"{slot.GetType().FullName}.{nameof(ProgrammePublished.Slot.Speaker)} {TypedIdRule}")
            .And.NotContain(violation => violation.StartsWith($"{contract.GetType().FullName}.", StringComparison.Ordinal));
    }

    [Fact]
    public void ContractWithGuids_IsNoViolation()
    {
        var contract = new HallClosed(Guid.CreateVersion7(), null, "Hall 1");

        var violations = s_violations.Value;

        violations.Should().NotContain(violation => violation.StartsWith(contract.GetType().FullName!, StringComparison.Ordinal));
    }

    [Fact]
    public void ContractWithAnIdOnlyInALambdaOrAnIterator_IsNoViolation()
    {
        var contract = new PosterHung(Guid.CreateVersion7());

        var violations = s_violations.Value;

        violations.Should().NotContain(violation => violation.StartsWith(contract.GetType().FullName!, StringComparison.Ordinal));
    }

    [Fact]
    public void CommandWithAnId_IsNoViolation()
    {
        var command = new CancelBookingCommand(BookingId.New());

        var violations = s_violations.Value;

        violations.Should().NotContain(violation => violation.EndsWith(TypedIdRule, StringComparison.Ordinal)
            && violation.StartsWith(command.GetType().FullName!, StringComparison.Ordinal));
    }

    // A contract whose base type is in an assembly that does not exist: the runtime cannot load it, so it cannot be checked.
    [Fact]
    public void ContractThatCannotBeLoaded_IsAViolation()
    {
        var assembly = _fixtures.WriteUnloadableContract("Acme.Contracts", "SessionMoved");

        var violations = YafArchitectureRules.For(assembly).Violations();

        violations.Should().Equal(
            "Acme.Contracts.SessionMoved cannot be read: an integration event contract must load to be checked (ADR-0048).");
    }

    [Fact]
    public void TypeThatIsAJobAndAContract_IsAViolation()
    {
        var type = new HallCleaned("Hall 1");

        var violations = s_violations.Value;

        violations.Should().Contain($"{type.GetType().FullName} {JobRule}");
    }

    [Fact]
    public void JobAndContractWithTheSameMembers_IsNoViolation()
    {
        Type[] types = [new ReopenHall("Hall 1").GetType(), new HallReopened("Hall 1").GetType()];

        var violations = s_violations.Value;

        violations.Should().NotContain(violation => types.Any(type => violation.StartsWith(type.FullName!, StringComparison.Ordinal)));
    }

    // The job with the same members as the contract HallReopened, in a namespace of its own.
    private sealed record ReopenHall(string Hall) : IJob;
}
