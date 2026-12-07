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
}
