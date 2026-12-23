using Microsoft.Extensions.Options;
using YAF.Infrastructure.Idempotency;

namespace Infrastructure.Tests.Idempotency;

// 10 §2 row Idempotency; 04 §6 (Idempotency:Retention, 24 hours); plan 0038, T11.
public sealed class IdempotencyOptionsTests
{
    [Fact]
    public void Retention_DefaultsTo24Hours()
    {
        var options = new IdempotencyOptions();

        options.Retention.Should().Be(TimeSpan.FromHours(24));
        new IdempotencyOptionsValidator().Validate(Options.DefaultName, options).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Retention_RefusesZeroAndNegative(int hours)
    {
        var result = new IdempotencyOptionsValidator().Validate(Options.DefaultName, new IdempotencyOptions { Retention = TimeSpan.FromHours(hours) });

        result.Failures.Should().ContainSingle().Which.Should().Contain(nameof(IdempotencyOptions.Retention));
    }
}
