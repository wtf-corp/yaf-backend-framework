using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YAF.Core;

namespace YAF.Http.Json;

// 08 §3 Update: binds a JSON Merge Patch body to Optional<T> members. A missing member is never read, so it keeps default, which is None;
// null and any other value are read as T and become Some. The converter of a struct is handed null tokens (JsonConverter<T>.HandleNull is
// true for value types, System.Text.Json 11.0.1). A converter cannot leave a property out, so SkipUnsupplied, a modifier of the type info
// resolver, does that on writing: an unsupplied optional writes nothing, a supplied one its value.
internal sealed class OptionalJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) => IsOptional(typeToConvert);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(OptionalJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    public static void SkipUnsupplied(JsonTypeInfo typeInfo)
    {
        foreach (var property in typeInfo.Properties)
        {
            if (IsOptional(property.PropertyType))
            {
                // default(Optional<T>) is the unsupplied optional, and Optional<T>.Equals tells a supplied null apart from it.
                var unsupplied = Activator.CreateInstance(property.PropertyType);
                property.ShouldSerialize = (_, value) => !Equals(value, unsupplied);
            }
        }
    }

    private static bool IsOptional(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Optional<>);

    private sealed class OptionalJsonConverter<T> : JsonConverter<Optional<T>>
    {
        public override Optional<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            JsonSerializer.Deserialize<T>(ref reader, options)!;

        // Reached for an unsupplied optional only where SkipUnsupplied cannot leave it out, such as an element of a collection.
        public override void Write(Utf8JsonWriter writer, Optional<T> value, JsonSerializerOptions options)
        {
            if (value.HasValue)
            {
                JsonSerializer.Serialize(writer, value.Value, options);
            }
            else
            {
                writer.WriteNullValue();
            }
        }
    }
}
