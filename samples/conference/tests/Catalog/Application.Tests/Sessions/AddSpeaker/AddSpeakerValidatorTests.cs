using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.AddSpeaker;

public sealed class AddSpeakerValidatorTests
{
    private static readonly AddSpeakerCommand s_valid = new(SessionId.New(), SyntheticData.Email(1, "speaker"), "Ada", "Lovelace");

    private readonly AddSpeakerValidator _validator = new();

    [Fact]
    public async Task Validate_Valid_SucceedsAsync()
    {
        var result = await _validator.ValidateAsync(s_valid, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("")]
    public async Task Validate_InvalidEmail_FailsAtEmailAsync(string email)
    {
        var result = await _validator.ValidateAsync(s_valid with { Email = email }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(ValueObjectErrors.InvalidEmailAddress);
        result.FirstError.Target.Should().Be("email");
    }

    [Fact]
    public async Task Validate_NullEmail_FailsAtEmailAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Email = null! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(ValueObjectErrors.InvalidEmailAddress);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Validate_MissingGivenName_FailsWithGivenNameRequiredAsync(string? givenName)
    {
        var result = await _validator.ValidateAsync(s_valid with { GivenName = givenName! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(AddSpeakerValidator.Errors.GivenNameRequired);
        result.FirstError.Target.Should().Be("givenName");
    }

    [Fact]
    public async Task Validate_GivenNameTooLong_FailsAtGivenNameAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { GivenName = new string('a', 101) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(AddSpeakerValidator.Errors.GivenNameTooLong);
        result.FirstError.Target.Should().Be("givenName");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task Validate_MissingFamilyName_FailsWithFamilyNameRequiredAsync(string? familyName)
    {
        var result = await _validator.ValidateAsync(s_valid with { FamilyName = familyName! }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(AddSpeakerValidator.Errors.FamilyNameRequired);
        result.FirstError.Target.Should().Be("familyName");
    }

    [Fact]
    public async Task Validate_FamilyNameTooLong_FailsAtFamilyNameAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { FamilyName = new string('a', 101) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(AddSpeakerValidator.Errors.FamilyNameTooLong);
        result.FirstError.Target.Should().Be("familyName");
    }

    [Fact]
    public async Task Validate_LongestNames_SucceedsAsync()
    {
        var command = s_valid with { GivenName = new string('a', 100), FamilyName = new string('b', 100) };

        var result = await _validator.ValidateAsync(command, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }
}
