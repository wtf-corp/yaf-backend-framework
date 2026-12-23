using YAF.Domain;

namespace Domain.Tests.Aggregates;

public sealed class AggregateVersionTests
{
    [Fact]
    public void Matches_TheSameToken_IsTrue()
    {
        var token = Guid.NewGuid();

        AggregateVersion.From(token).Matches(AggregateVersion.From(token)).Should().BeTrue();
    }

    [Fact]
    public void Matches_AnotherToken_IsFalse()
    {
        AggregateVersion.From(Guid.NewGuid()).Matches(AggregateVersion.From(Guid.NewGuid())).Should().BeFalse();
    }

    [Fact]
    public void Matches_TheVersionOfANewAggregate_IsFalse()
    {
        var never = default(AggregateVersion);

        never.Matches(AggregateVersion.From(Guid.Empty)).Should().BeFalse();
        never.Matches(AggregateVersion.From(Guid.NewGuid())).Should().BeFalse();
    }
}
