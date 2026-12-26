using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YAF.Application.Errors;

namespace YAF.Persistence.EfCore.Paging;

// The opaque token of a cursor (05 §3): base64url of {"h": hash of the sort, "v": the last row's sort values}. It is opaque to clients,
// not secret: the hash binds it to the sort's names and directions, so a token read under another sort is refused, and a value that does
// not read as its key's type is refused too. Neither the exception nor its message carries the token or its values.
internal static class CursorToken
{
    private const string Refused = "The cursor does not belong to this list.";

    internal static string Write<TRow>(IReadOnlyList<SortMap<TRow>.Key> sort, IReadOnlyList<object?> values)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("h", Hash(sort));
            writer.WriteStartArray("v");
            foreach (var value in values)
            {
                JsonSerializer.Serialize(writer, value, value?.GetType() ?? typeof(object));
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Base64Url.EncodeToString(buffer.WrittenSpan);
    }

    internal static object?[] Read<TRow>(IReadOnlyList<SortMap<TRow>.Key> sort, string token)
    {
        try
        {
            using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(token));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("h", out var hash)
                || hash.ValueKind != JsonValueKind.String
                || hash.GetString() != Hash(sort)
                || !root.TryGetProperty("v", out var values)
                || values.ValueKind != JsonValueKind.Array
                || values.GetArrayLength() != sort.Count)
            {
                throw new InvalidCursorException(Refused);
            }

            return [.. values.EnumerateArray().Select((value, index) => value.Deserialize(sort[index].Selector.ReturnType))];
        }
        catch (Exception exception) when (exception is FormatException or JsonException or NotSupportedException)
        {
            throw new InvalidCursorException(Refused, exception);
        }
    }

    // The sort's names and directions, id included, as "-startsAt,title,id", hashed so that the token does not spell the sort out.
    private static string Hash<TRow>(IReadOnlyList<SortMap<TRow>.Key> sort)
    {
        var names = string.Join(',', sort.Select(key => key.Descending ? $"-{key.Name}" : key.Name));
        return Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(names)).AsSpan(0, 12));
    }
}
