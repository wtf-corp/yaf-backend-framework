using YAF.Application.Errors;
using YAF.Persistence.EfCore.Paging;

namespace Persistence.EfCore.Tests.Paging;

// The cursor of a sorted list (05 §3): its limit is clamped like a page's, its sort is a whitelist that ends on the id, and its token
// carries the last row's sort values bound to the sort they were read under. A forged token or one of another sort is refused.
public sealed class CursorTests
{
    private static readonly SortMap<CourseRow> s_map = new SortMap<CourseRow>(x => x.Id)
        .Add("title", x => x.Title)
        .Add("startsAt", x => x.StartsAt);

    private static readonly Guid s_id = Guid.Parse("00000000-0000-0000-0000-000000000017");
    private static readonly DateTimeOffset s_startsAt = new(2030, 3, 4, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public void Token_RoundTripsTheLastRowsSortValues()
    {
        var sort = s_map.Resolve("title,-startsAt");
        var lastRow = new CourseRow(s_id, "Course 0001", s_startsAt);
        var token = CursorToken.Write(sort, [lastRow.Title, lastRow.StartsAt, lastRow.Id]);

        var values = CursorToken.Read(sort, token);

        values.Should().Equal(lastRow.Title, lastRow.StartsAt, lastRow.Id);
    }

    [Fact]
    public void Limit_IsClampedToMaxLimit()
    {
        var cursor = new Cursor("token", 500).Clamp(new PagingOptions());

        cursor.Should().Be(new Cursor("token", 200));
    }

    [Theory]
    [InlineData("not a token!")]
    [InlineData("bm90IGpzb24")]
    [InlineData("eyJoIjoieCIsInYiOltdfQ")]
    public void AForgedToken_ThrowsInvalidCursorException(string token)
    {
        var sort = s_map.Resolve("title");

        var read = () => CursorToken.Read(sort, token);

        read.Should().ThrowExactly<InvalidCursorException>();
    }

    [Fact]
    public void AForgedToken_WithTheRightHashButWrongValues_ThrowsInvalidCursorException()
    {
        var sort = s_map.Resolve("startsAt");
        var token = CursorToken.Write(sort, ["not a date", s_id]);

        var read = () => CursorToken.Read(sort, token);

        read.Should().ThrowExactly<InvalidCursorException>();
    }

    [Fact]
    public void ATokenOfAnotherSort_ThrowsInvalidCursorException()
    {
        var token = CursorToken.Write(s_map.Resolve("title"), ["Course 0001", s_id]);

        var read = () => CursorToken.Read(s_map.Resolve("-title"), token);

        read.Should().ThrowExactly<InvalidCursorException>();
    }

    [Fact]
    public void SortMap_AppendsTheIdAsTheLastKey()
    {
        var sort = s_map.Resolve("-startsAt");

        sort.Select(key => (key.Name, key.Descending)).Should().Equal(("startsAt", true), ("id", false));
    }

    [Fact]
    public void SortMap_RefusesAnUnknownName()
    {
        var resolve = () => s_map.Resolve("price");

        resolve.Should().Throw<ArgumentException>();
    }

    private sealed record CourseRow(Guid Id, string Title, DateTimeOffset StartsAt);
}
