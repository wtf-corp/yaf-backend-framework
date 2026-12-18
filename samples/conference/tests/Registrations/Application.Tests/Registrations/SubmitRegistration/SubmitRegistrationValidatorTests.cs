using YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Registrations.SubmitRegistration;

public sealed class SubmitRegistrationValidatorTests
{
    private static readonly SubmitRegistrationCommand s_valid = new(AttendeeId.New(), SessionId.New());

    private readonly SubmitRegistrationValidator _validator = new();

    [Fact]
    public async Task Validate_Valid_SucceedsAsync()
    {
        var result = await _validator.ValidateAsync(s_valid, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Validate_NoAttendee_FailsWithAttendeeRequiredAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { AttendeeId = default }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(SubmitRegistrationValidator.Errors.AttendeeRequired);
        result.FirstError.Target.Should().Be("attendeeId");
        result.FirstError.Code.Should().Be("registrations.submit_registration_validator.attendee_required");
    }

    [Fact]
    public async Task Validate_NoSession_FailsWithSessionRequiredAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { SessionId = default }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(SubmitRegistrationValidator.Errors.SessionRequired);
        result.FirstError.Target.Should().Be("sessionId");
        result.FirstError.Code.Should().Be("registrations.submit_registration_validator.session_required");
    }
}
