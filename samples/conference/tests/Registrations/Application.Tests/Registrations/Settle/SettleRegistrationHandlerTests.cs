using YAF.Application.Authorization;
using YAF.Application.BusinessEvents;
using YAF.Core.Classification;
using YAF.Samples.Conference.Registrations.Application.Registrations.Settle;
using YAF.Samples.Conference.Registrations.Application.Tests.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.Settle;

public sealed class SettleRegistrationHandlerTests
{
    private readonly InMemoryRegistrationRepository _registrations = new(new ListTracker());
    private readonly RecordingBusinessEvents _events = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Confirm_PendingRegistration_ConfirmsAndRecordsRegistrationConfirmedAsync()
    {
        var registration = await StoreAsync();

        var result = await new ConfirmRegistrationHandler(_registrations, _events).HandleAsync(new ConfirmRegistrationCommand(registration.Id), _ct);

        result.ShouldSucceed();
        registration.Status.Should().Be(RegistrationStatus.Confirmed);
        _events.Recorded.Should().Equal(new BusinessEvent("registration.confirmed", registration.Id));
    }

    [Fact]
    public async Task Confirm_RejectedRegistration_SucceedsAndChangesNothingAsync()
    {
        var registration = await StoreAsync();
        registration.Reject("catalog.session.not_open").ShouldSucceed();

        var result = await new ConfirmRegistrationHandler(_registrations, _events).HandleAsync(new ConfirmRegistrationCommand(registration.Id), _ct);

        result.ShouldSucceed();
        (registration.Status, registration.Reason).Should().Be((RegistrationStatus.Rejected, "catalog.session.not_open"));
        _events.Recorded.Should().BeEmpty();
    }

    [Fact]
    public async Task Confirm_UnknownRegistration_FailsAsNotFoundAsync()
    {
        var result = await new ConfirmRegistrationHandler(_registrations, _events)
            .HandleAsync(new ConfirmRegistrationCommand(RegistrationId.New()), _ct);

        result.ShouldFailWith(Registration.Errors.NotFound);
        _events.Recorded.Should().BeEmpty();
    }

    [Fact]
    public async Task Reject_PendingRegistration_RejectsWithTheReasonAsync()
    {
        var registration = await StoreAsync();

        var result = await new RejectRegistrationHandler(_registrations)
            .HandleAsync(new RejectRegistrationCommand(registration.Id, "catalog.session.seat_limit_exceeded"), _ct);

        result.ShouldSucceed();
        (registration.Status, registration.Reason).Should().Be((RegistrationStatus.Rejected, "catalog.session.seat_limit_exceeded"));
    }

    [Fact]
    public async Task Cancel_CancelledRegistration_SucceedsAndKeepsTheFirstReasonAsync()
    {
        var registration = await StoreAsync();
        registration.Cancel("registrations.registration.timed_out").ShouldSucceed();

        var result = await new CancelRegistrationHandler(_registrations)
            .HandleAsync(new CancelRegistrationCommand(registration.Id, "registrations.registration.session_cancelled"), _ct);

        result.ShouldSucceed();
        (registration.Status, registration.Reason).Should().Be((RegistrationStatus.Cancelled, "registrations.registration.timed_out"));
    }

    // RequestMarkerTests holds every request to one marker; these carry SystemOnly (04 §9).
    [Fact]
    public void Commands_AreSystemOnly()
    {
        Type[] commands = [typeof(ConfirmRegistrationCommand), typeof(RejectRegistrationCommand), typeof(CancelRegistrationCommand)];

        commands.Should().AllSatisfy(command => command.IsDefined(typeof(SystemOnlyAttribute), inherit: false).Should().BeTrue());
    }

    // A reason is an error code, public as the memento's and SeatReservationRejectedV1's are, so a process manager may send it (04 §9).
    [Fact]
    public void Reasons_ArePublicData()
    {
        Type[] commands = [typeof(RejectRegistrationCommand), typeof(CancelRegistrationCommand)];

        commands.Should().AllSatisfy(command =>
            command.GetProperty("Reason")!.IsDefined(typeof(PublicDataAttribute), inherit: false).Should().BeTrue());
    }

    private async Task<Registration> StoreAsync()
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();
        await _registrations.AddAsync(registration, _ct).ConfigureAwait(true);
        return registration;
    }

    private sealed class RecordingBusinessEvents : IBusinessEventRecorder
    {
        public List<BusinessEvent> Recorded { get; } = [];

        public void Record(BusinessEvent businessEvent) => Recorded.Add(businessEvent);
    }
}
