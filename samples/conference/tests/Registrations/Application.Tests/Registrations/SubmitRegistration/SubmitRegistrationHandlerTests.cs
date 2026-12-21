using System.Reflection;
using YAF.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Application.Tests.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Registrations.Events;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.SubmitRegistration;

public sealed class SubmitRegistrationHandlerTests
{
    private readonly ListTracker _tracker = new();
    private readonly InMemoryAttendeeReadModel _attendees = new();
    private readonly InMemorySessionSummaryReadModel _sessions = new();
    private readonly InMemoryRegistrationRepository _registrations;
    private readonly SubmitRegistrationHandler _handler;
    private readonly AttendeeId _attendee = AttendeeId.New();
    private readonly SessionId _session = SessionId.New();

    public SubmitRegistrationHandlerTests()
    {
        _registrations = new InMemoryRegistrationRepository(_tracker);
        _handler = new SubmitRegistrationHandler(_attendees, _sessions, _registrations);
        _attendees.Add(new GetAttendeeResponse(_attendee, SyntheticData.Email(1), "Given-0001", "Family-0001", null));
        _sessions.Add(new SessionSummary(_session, "Event storming", null, 30));
    }

    [Fact]
    public async Task Handle_StoresAPendingRegistrationAndRaisesRegistrationSubmittedAsync()
    {
        var response = (await _handler.HandleAsync(new SubmitRegistrationCommand(_attendee, _session), TestContext.Current.CancellationToken))
            .ShouldSucceed();

        var stored = _registrations.Stored.Should().ContainSingle().Subject;
        (stored.Id, stored.AttendeeId, stored.SessionId, stored.Status).Should().Be((response.Id, _attendee, _session, RegistrationStatus.Pending));
        _tracker.DequeueDomainEvents().Should().ContainSingle().Which.Should().BeOfType<RegistrationSubmitted>()
            .Which.Should().BeEquivalentTo(new { RegistrationId = response.Id, AttendeeId = _attendee, SessionId = _session });
    }

    [Fact]
    public async Task Handle_ReadsNoAttendeeDataAsync()
    {
        (await _handler.HandleAsync(new SubmitRegistrationCommand(_attendee, _session), TestContext.Current.CancellationToken)).ShouldSucceed();

        _attendees.DataReads.Should().Be(0);
    }

    [Fact]
    public async Task Handle_UnknownAttendee_FailsAndStoresNothingAsync()
    {
        var result = await _handler.HandleAsync(new SubmitRegistrationCommand(AttendeeId.New(), _session), TestContext.Current.CancellationToken);

        result.ShouldFailWith(SubmitRegistrationHandler.Errors.UnknownAttendee);
        result.FirstError.Target.Should().Be("attendeeId");
        _registrations.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_SessionWithoutASummary_FailsAndStoresNothingAsync()
    {
        var result = await _handler.HandleAsync(new SubmitRegistrationCommand(_attendee, SessionId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(SubmitRegistrationHandler.Errors.UnknownSession);
        result.FirstError.Target.Should().Be("sessionId");
        _registrations.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_NeitherKnown_FailsWithBothAsync()
    {
        var result = await _handler.HandleAsync(
            new SubmitRegistrationCommand(AttendeeId.New(), SessionId.New()), TestContext.Current.CancellationToken);

        result.Errors.Select(error => error.Code).Should().Equal(
            SubmitRegistrationHandler.Errors.UnknownAttendee.Code, SubmitRegistrationHandler.Errors.UnknownSession.Code);
        _registrations.Stored.Should().BeEmpty();
    }

    [Fact]
    public void Refusals_AreCodesOfTheRegistration()
    {
        SubmitRegistrationHandler.Errors.UnknownAttendee.Code.Should().Be("registrations.registration.unknown_attendee");
        SubmitRegistrationHandler.Errors.UnknownSession.Code.Should().Be("registrations.registration.unknown_session");
    }

    [Fact]
    public void Command_RequiresRegistrationsSubmit()
    {
        var marker = typeof(SubmitRegistrationCommand).GetCustomAttribute<RequiresPermissionAttribute>();

        marker.Should().NotBeNull();
        (marker!.Feature, marker.Permission).Should().Be(("registrations", "submit"));
    }
}
