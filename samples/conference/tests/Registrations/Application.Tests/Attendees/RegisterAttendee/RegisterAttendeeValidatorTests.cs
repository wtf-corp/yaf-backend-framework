using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees.RegisterAttendee;

public sealed class RegisterAttendeeValidatorTests
{
    private static readonly RegisterAttendeeCommand s_valid = new(SyntheticData.Email(1), "Given-0001", "Family-0001", "Diet-0001");

    private readonly RegisterAttendeeValidator _validator = new();

    [Fact]
    public async Task Validate_Valid_SucceedsAsync()
    {
        var result = await _validator.ValidateAsync(s_valid, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Validate_LongestValues_SucceedsAsync()
    {
        var command = s_valid with { GivenName = new string('a', 100), FamilyName = new string('b', 100), DietaryNote = new string('c', 500) };

        var result = await _validator.ValidateAsync(command, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Validate_NoDietaryNote_SucceedsAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { DietaryNote = null }, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Validate_InvalidEmail_FailsAtEmailAsync(string? email)
    {
        var result = await _validator.ValidateAsync(s_valid with { Email = email! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(ValueObjectErrors.InvalidEmailAddress);
        result.FirstError.Target.Should().Be("email");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Validate_MissingGivenName_FailsWithGivenNameRequiredAsync(string? givenName)
    {
        var result = await _validator.ValidateAsync(s_valid with { GivenName = givenName! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(Attendee.Errors.GivenNameRequired);
        result.FirstError.Target.Should().Be("givenName");
    }

    [Fact]
    public async Task Validate_GivenNameTooLong_FailsAtGivenNameAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { GivenName = new string('a', 101) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(RegisterAttendeeValidator.Errors.GivenNameTooLong);
        result.FirstError.Target.Should().Be("givenName");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Validate_MissingFamilyName_FailsWithFamilyNameRequiredAsync(string? familyName)
    {
        var result = await _validator.ValidateAsync(s_valid with { FamilyName = familyName! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(Attendee.Errors.FamilyNameRequired);
        result.FirstError.Target.Should().Be("familyName");
    }

    [Fact]
    public async Task Validate_FamilyNameTooLong_FailsAtFamilyNameAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { FamilyName = new string('b', 101) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(RegisterAttendeeValidator.Errors.FamilyNameTooLong);
        result.FirstError.Target.Should().Be("familyName");
    }

    [Fact]
    public async Task Validate_DietaryNoteTooLong_FailsAtDietaryNoteAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { DietaryNote = new string('c', 501) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(RegisterAttendeeValidator.Errors.DietaryNoteTooLong);
        result.FirstError.Target.Should().Be("dietaryNote");
    }
}
