using YAF.Persistence.EfCore.Paging;

namespace Persistence.EfCore.Tests.Paging;

// The clamp of a page (05 §3) is arithmetic: the limit is kept within [1, PagingOptions.MaxLimit] and the offset at zero or above.
public sealed class PagingTests
{
    private static readonly PagingOptions s_options = new();

    [Fact]
    public void Page_AboveMaxLimit_IsClamped()
    {
        var page = new Page(40, 500).Clamp(s_options);

        page.Should().Be(new Page(40, 200));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Page_BelowOne_IsClamped(int limit)
    {
        var page = new Page(-1, limit).Clamp(s_options);

        page.Should().Be(new Page(0, 1));
    }
}
