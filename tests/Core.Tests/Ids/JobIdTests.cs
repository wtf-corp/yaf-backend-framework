using YAF.Core.Ids;

namespace Core.Tests.Ids;

public sealed class JobIdTests
{
    private static readonly Guid s_value = new("0193a5b2-7c4d-7e8f-9a0b-1c2d3e4f5a6b");

    [Fact]
    public void New_GivesAVersion7Id()
    {
        var id = JobId.New();

        id.Value.Version.Should().Be(7);
    }

    [Fact]
    public void From_RoundTripsItsValue()
    {
        var id = JobId.From(s_value);

        id.Value.Should().Be(s_value);
    }
}
