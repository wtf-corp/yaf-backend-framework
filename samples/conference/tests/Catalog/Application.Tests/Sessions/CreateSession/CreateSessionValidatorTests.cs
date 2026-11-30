using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CreateSession;

public sealed class CreateSessionValidatorTests
{
    private static readonly CreateSessionCommand s_valid = new("Domain modelling", 30, "talk", 49.00m, "EUR");

    private readonly CreateSessionValidator _validator = new();

    [Fact]
    public async Task Validate_Valid_SucceedsAsync()
    {
        var result = await _validator.ValidateAsync(s_valid, TestContext.Current.CancellationToken);

        result.ShouldSucceed();
    }

    [Fact]
    public async Task Validate_TitleTooLong_FailsAtTitleAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Title = new string('a', 201) }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(CreateSessionValidator.Errors.TitleTooLong);
        result.FirstError.Target.Should().Be("title");
    }

    [Fact]
    public async Task Validate_BlankTitle_FailsWithTitleRequiredAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Title = " " }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.TitleRequired);
    }

    [Fact]
    public async Task Validate_CapacityAboveLimit_FailsAtCapacityAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Capacity = 10_001 }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(CreateSessionValidator.Errors.CapacityOutOfRange);
        result.FirstError.Target.Should().Be("capacity");
    }

    [Fact]
    public async Task Validate_UnknownFormat_FailsAtFormatAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Format = "keynote" }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(CreateSessionValidator.Errors.UnknownFormat);
        result.FirstError.Target.Should().Be("format");
    }

    [Fact]
    public async Task Validate_NegativePrice_FailsAtPriceAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Price = -1m }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(CreateSessionValidator.Errors.PriceNegative);
        result.FirstError.Target.Should().Be("price");
    }

    [Fact]
    public async Task Validate_UnknownCurrency_FailsAtCurrencyAsync()
    {
        var result = await _validator.ValidateAsync(s_valid with { Currency = "XXQ" }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(CreateSessionValidator.Errors.UnknownCurrency);
        result.FirstError.Target.Should().Be("currency");
    }
}
