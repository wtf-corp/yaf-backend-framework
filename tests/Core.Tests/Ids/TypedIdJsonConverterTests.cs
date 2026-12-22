using System.Text.Json;
using YAF.Core.Ids;

namespace Core.Tests.Ids;

public sealed class TypedIdJsonConverterTests
{
    private static readonly Guid s_value = new("0193a5b2-7c4d-7e8f-9a0b-1c2d3e4f5a6b");

    private static readonly JsonSerializerOptions s_options = new() { Converters = { new TypedIdJsonConverter<TenantId>() } };

    [Fact]
    public void Write_TypedId_WritesTheGuidInFormatD()
    {
        var json = JsonSerializer.Serialize(TenantId.From(s_value), s_options);

        json.Should().Be($"\"{s_value:D}\"");
    }

    [Fact]
    public void Read_GuidString_GivesBackTheId()
    {
        var id = JsonSerializer.Deserialize<TenantId>($"\"{s_value:D}\"", s_options);

        id.Should().Be(TenantId.From(s_value));
    }

    [Fact]
    public void Write_NullableTypedIdWithoutValue_WritesNullAndReadsItBack()
    {
        TenantId? none = null;

        var json = JsonSerializer.Serialize(none, s_options);

        json.Should().Be("null");
        JsonSerializer.Deserialize<TenantId?>(json, s_options).Should().BeNull();
    }

    [Fact]
    public void Write_NullableTypedIdWithValue_RoundTrips()
    {
        TenantId? id = TenantId.From(s_value);

        var json = JsonSerializer.Serialize(id, s_options);

        json.Should().Be($"\"{s_value:D}\"");
        JsonSerializer.Deserialize<TenantId?>(json, s_options).Should().Be(id);
    }

    [Fact]
    public void Write_ListOfTypedIds_RoundTrips()
    {
        List<TenantId> ids = [TenantId.From(s_value), TenantId.From(Guid.Empty)];

        var json = JsonSerializer.Serialize(ids, s_options);

        json.Should().Be($"[\"{s_value:D}\",\"{Guid.Empty:D}\"]");
        JsonSerializer.Deserialize<List<TenantId>>(json, s_options).Should().Equal(ids);
    }

    [Theory]
    [InlineData("\"not-a-guid-7f3a\"", "not-a-guid-7f3a")]
    [InlineData("4711", "4711")]
    public void Read_NotAGuidString_ThrowsWithoutTheValue(string json, string value)
    {
        var read = () => JsonSerializer.Deserialize<TenantId>(json, s_options);

        var thrown = read.Should().Throw<Exception>().Which;
        thrown.Should().Match<Exception>(e => e is JsonException || e is FormatException);
        thrown.Message.Should().NotContain(value);
    }
}
