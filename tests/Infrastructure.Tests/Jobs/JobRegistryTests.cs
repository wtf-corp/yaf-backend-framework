using Infrastructure.Tests.Jobs.Fixtures;
using YAF.Application.Registration;
using YAF.Infrastructure.Jobs;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1 (stable names, [SecretData] refused); plan 0032, T19, Q8 and the decision log (no analyzer: the registry refuses at start).
public sealed class JobRegistryTests
{
    [Fact]
    public void TwoTypesWithOneName_AreRefused()
    {
        var registry = new JobRegistry();
        registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        var add = () => registry.Add(SampleJobs.Listed(new CloseHall(Guid.Empty)));

        add.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(CloseSession)).And.Contain(nameof(CloseHall)).And.Contain("tests.close-session");
    }

    [Fact]
    public void JobTypeWithoutTheAttribute_IsRefused()
    {
        var add = () => new JobRegistry().Add(SampleJobs.Listed(new Unnamed(Guid.Empty)));

        add.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(nameof(Unnamed)).And.Contain("[Job(name)]");
    }

    [Fact]
    public void TwoHandlersOfOneJob_AreRefused()
    {
        var registry = new JobRegistry();
        registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        var add = () => registry.Add(JobHandlerRegistration.Create<CloseSession, OtherHandler<CloseSession>>());

        add.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(CloseSession)).And.Contain("ListedHandler").And.Contain("OtherHandler");
    }

    [Fact]
    public void SameHandlerTwice_IsListedOnce()
    {
        var registry = new JobRegistry();
        registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        registry.Jobs.Should().ContainSingle();
    }

    [Fact]
    public void TypeWithASecretMember_IsRefused()
    {
        var add = () => new JobRegistry().Add(SampleJobs.Listed(new OpenDoor("0000")));

        add.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain(nameof(OpenDoor)).And.Contain(nameof(OpenDoor.DoorCode)).And.Contain("[SecretData]");
    }

    [Fact]
    public void TypeWithPersonalData_IsClassified()
    {
        var registry = new JobRegistry();

        var personal = registry.Add(SampleJobs.Listed(new RemindSpeaker(SyntheticData.Email(1))));
        var plain = registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        (personal.IsClassified, plain.IsClassified).Should().Be((true, false));
    }

    [Fact]
    public void Find_ByNameAndByType()
    {
        var registry = new JobRegistry();
        var added = registry.Add(SampleJobs.Listed(new CloseSession(Guid.Empty)));

        registry.TryFind("tests.close-session", out var byName).Should().BeTrue();
        registry.TryFind(typeof(CloseSession), out var byType).Should().BeTrue();
        (byName, byType).Should().Be((added, added));
        (added.Name, added.Type, added.Handler.HandlerType).Should().Be(("tests.close-session", typeof(CloseSession), typeof(ListedHandler<CloseSession>)));
        registry.TryFind("tests.unknown", out _).Should().BeFalse();
        registry.TryFind(typeof(CloseHall), out _).Should().BeFalse();
    }
}
