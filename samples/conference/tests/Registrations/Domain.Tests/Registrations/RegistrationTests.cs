using System.Reflection;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Core.Classification;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Registrations.Events;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Domain.Tests.Registrations;

public sealed class RegistrationTests
{
    private const string Reason = "reason-0001";

    [Fact]
    public void Submit_GivesAPendingRegistrationAndRaisesRegistrationSubmitted()
    {
        var id = RegistrationId.New();
        var attendee = AttendeeId.New();
        var session = SessionId.New();

        var registration = Registration.Submit(id, attendee, session).ShouldSucceed();

        registration.Status.Should().Be(RegistrationStatus.Pending);
        registration.Reason.Should().BeNull();
        var submitted = DomainEventAssert.Raised<RegistrationSubmitted>(registration);
        submitted.RegistrationId.Should().Be(id);
        submitted.AttendeeId.Should().Be(attendee);
        submitted.SessionId.Should().Be(session);
        AggregateAssert.InvariantsHold(registration);
    }

    [Fact]
    public void Confirm_FromPending_IsConfirmed()
    {
        var registration = Submitted();

        registration.Confirm().ShouldSucceed();

        registration.Status.Should().Be(RegistrationStatus.Confirmed);
        registration.Reason.Should().BeNull();
    }

    [Fact]
    public void Reject_FromPending_KeepsTheReason()
    {
        var registration = Submitted();

        registration.Reject(Reason).ShouldSucceed();

        registration.Status.Should().Be(RegistrationStatus.Rejected);
        registration.Reason.Should().Be(Reason);
    }

    [Theory]
    [InlineData(RegistrationStatus.Pending)]
    [InlineData(RegistrationStatus.Confirmed)]
    public void Cancel_FromPendingOrConfirmed_IsCancelled(RegistrationStatus status)
    {
        var registration = InStatus(status);

        registration.Cancel(Reason).ShouldSucceed();

        registration.Status.Should().Be(RegistrationStatus.Cancelled);
        registration.Reason.Should().Be(Reason);
    }

    [Fact]
    public void Confirm_AfterCancel_IsRefused()
    {
        var registration = Submitted();
        registration.Cancel(Reason).ShouldSucceed();

        var result = registration.Confirm();

        result.ShouldFailWith(Registration.Errors.TransitionNotAllowed);
        registration.Status.Should().Be(RegistrationStatus.Cancelled);
        registration.Reason.Should().Be(Reason);
    }

    [Theory]
    [InlineData(RegistrationStatus.Confirmed, RegistrationTrigger.Confirm)]
    [InlineData(RegistrationStatus.Confirmed, RegistrationTrigger.Reject)]
    [InlineData(RegistrationStatus.Rejected, RegistrationTrigger.Confirm)]
    [InlineData(RegistrationStatus.Rejected, RegistrationTrigger.Reject)]
    [InlineData(RegistrationStatus.Rejected, RegistrationTrigger.Cancel)]
    [InlineData(RegistrationStatus.Cancelled, RegistrationTrigger.Confirm)]
    [InlineData(RegistrationStatus.Cancelled, RegistrationTrigger.Reject)]
    [InlineData(RegistrationStatus.Cancelled, RegistrationTrigger.Cancel)]
    public void Trigger_NotAllowedFromTheStatus_FailsWithTransitionNotAllowedAndChangesNothing(RegistrationStatus status, RegistrationTrigger trigger)
    {
        var registration = InStatus(status, "reason-0002");

        var result = Take(registration, trigger);

        result.ShouldFailWith(Registration.Errors.TransitionNotAllowed);
        registration.Status.Should().Be(status);
        registration.Reason.Should().Be("reason-0002");
    }

    [Fact]
    public void Errors_HaveTheRegistrationCodes()
    {
        var codes = new[] { Registration.Errors.NotFound.Code, Registration.Errors.TransitionNotAllowed.Code };

        codes.Should().Equal("registrations.registration.not_found", "registrations.registration.transition_not_allowed");
    }

    [Fact]
    public void Lifecycle_MermaidExport_MatchesTheCommittedDiagram()
    {
        var committed = File.ReadAllText(Path.Combine(SampleRoot(), "docs", "registrations", "lifecycle.md")).ReplaceLineEndings("\n");

        var exported = Registration.Lifecycle.ToMermaid();

        committed.Should().Contain("```mermaid\n" + exported + "```\n");
    }

    [Fact]
    public void Lifecycle_EveryStateReachable_AndNonFinalStatesHaveAnExit() =>
        StateMachineAssert.IsWellFormed(
            Registration.Lifecycle, RegistrationStatus.Pending, [RegistrationStatus.Rejected, RegistrationStatus.Cancelled]);

    [Fact]
    public void Memento_RoundTrips()
    {
        var registration = Submitted();

        MementoAssert.RoundTrips(registration, () => new RegistrationMemento());
    }

    [Fact]
    public void Memento_RoundTripsTheStatusAndTheReason()
    {
        var registration = Submitted();
        registration.Reject(Reason).ShouldSucceed();
        var memento = new RegistrationMemento();

        registration.Snapshot(memento);
        var restored = Registration.Restore(memento);

        MementoAssert.RoundTrips(registration, () => new RegistrationMemento());
        restored.Status.Should().Be(RegistrationStatus.Rejected);
        restored.Reason.Should().Be(Reason);
        restored.AttendeeId.Should().Be(registration.AttendeeId);
        restored.SessionId.Should().Be(registration.SessionId);
    }

    [Fact]
    public void Memento_ClassifiesEveryMember()
    {
        var classifications = typeof(Registration.IMemento)
            .GetProperties()
            .ToDictionary(property => property.Name, property => property.GetCustomAttribute<DataClassificationAttribute>()?.GetType());

        classifications.Should().BeEquivalentTo(new Dictionary<string, Type?>
        {
            [nameof(Registration.IMemento.AttendeeId)] = typeof(InternalDataAttribute),
            [nameof(Registration.IMemento.SessionId)] = typeof(PublicDataAttribute),
            [nameof(Registration.IMemento.Status)] = typeof(PublicDataAttribute),
            [nameof(Registration.IMemento.Reason)] = typeof(PublicDataAttribute),
        });
    }

    private static Registration Submitted() => Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();

    // A registration as the store gives it back, in any status, without walking the lifecycle to it.
    private static Registration InStatus(RegistrationStatus status, string? reason = null) =>
        Registration.Restore(new RegistrationMemento
        {
            Id = RegistrationId.New().Value,
            AttendeeId = AttendeeId.New(),
            SessionId = SessionId.New(),
            Status = status,
            Reason = reason,
        });

    private static YAF.Core.Results.Result Take(Registration registration, RegistrationTrigger trigger) => trigger switch
    {
        RegistrationTrigger.Confirm => registration.Confirm(),
        RegistrationTrigger.Reject => registration.Reject(Reason),
        RegistrationTrigger.Cancel => registration.Cancel(Reason),
        _ => throw new ArgumentOutOfRangeException(nameof(trigger)),
    };

    // The sample's own root, found from the test's output folder, so that the test runs wherever the sample is copied to.
    private static string SampleRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "Conference.slnx")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Conference.slnx was not found above the test's output folder.");
        }

        return directory.FullName;
    }
}
