using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees.RegisterAttendee;

public sealed class RegisterAttendeeHandlerTests
{
    private static readonly RegisterAttendeeCommand s_valid = new(SyntheticData.Email(1), "Given-0001", "Family-0001", "Diet-0001");

    private readonly ListTracker _tracker = new();
    private readonly InMemoryAttendeeRepository _attendees;
    private readonly RegisterAttendeeHandler _handler;

    public RegisterAttendeeHandlerTests()
    {
        _attendees = new InMemoryAttendeeRepository(_tracker);
        _handler = new RegisterAttendeeHandler(_attendees);
    }

    [Fact]
    public async Task Handle_StoresTheAttendeeAsync()
    {
        var response = (await _handler.HandleAsync(s_valid, TestContext.Current.CancellationToken)).ShouldSucceed();

        var stored = _attendees.Stored.Should().ContainSingle().Subject;
        stored.Id.Should().Be(response.Id);
        stored.Email.Value.Should().Be(SyntheticData.Email(1));
        (stored.GivenName, stored.FamilyName, stored.DietaryNote).Should().Be(("Given-0001", "Family-0001", "Diet-0001"));
    }

    [Fact]
    public async Task Handle_WithoutDietaryNote_StoresNoNoteAsync()
    {
        (await _handler.HandleAsync(s_valid with { DietaryNote = null }, TestContext.Current.CancellationToken)).ShouldSucceed();

        _attendees.Stored.Should().ContainSingle().Which.DietaryNote.Should().BeNull();
    }

    [Fact]
    public async Task Handle_InvalidEmail_FailsAndStoresNothingAsync()
    {
        var result = await _handler.HandleAsync(s_valid with { Email = "not an address" }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(ValueObjectErrors.InvalidEmailAddress);
        _attendees.Stored.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_BlankFamilyName_FailsAndStoresNothingAsync()
    {
        var result = await _handler.HandleAsync(s_valid with { FamilyName = " " }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(Attendee.Errors.FamilyNameRequired);
        _attendees.Stored.Should().BeEmpty();
    }
}
