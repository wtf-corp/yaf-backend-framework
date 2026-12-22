using System.Text.Json;
using System.Text.Json.Serialization;

namespace YAF.Core.Ids;

/// <summary>Writes a typed id as the <see cref="Guid"/> it wraps, a JSON string in format <c>D</c>, and reads it back.</summary>
/// <typeparam name="TId">The typed id.</typeparam>
/// <remarks>
/// Being public, it can be named by a typed id's <see cref="JsonConverterAttribute"/> and reached by a <see cref="JsonSerializerContext"/>
/// in any assembly. A JSON <c>null</c> of a nullable id is handled by the serializer, not by this converter.
/// </remarks>
/// <example>
/// A typed id does not name the converter by hand. For an id declared as
/// <code language="csharp">
/// [TypedId]
/// public readonly partial record struct SessionId;
/// </code>
/// the typed-id generator writes the other part of the type, which names this converter and implements <see cref="ITypedId{TSelf}"/>:
/// <code language="csharp">
/// [JsonConverter(typeof(TypedIdJsonConverter&lt;SessionId&gt;))]
/// readonly partial record struct SessionId : ITypedId&lt;SessionId&gt;, IParsable&lt;SessionId&gt; { … }
/// </code>
/// </example>
public sealed class TypedIdJsonConverter<TId> : JsonConverter<TId>
    where TId : struct, ITypedId<TId>
{
    /// <summary>Reads a guid string and returns the id that wraps it.</summary>
    /// <param name="reader">The reader, on a JSON string.</param>
    /// <param name="typeToConvert">The type to convert, <typeparamref name="TId"/>.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The id whose <see cref="ITypedId.Value"/> is the guid read.</returns>
    /// <exception cref="FormatException">The string is not a guid.</exception>
    /// <exception cref="InvalidOperationException">The token is not a string.</exception>
    public override TId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => TId.From(reader.GetGuid());

    /// <summary>Writes the guid that <paramref name="value"/> wraps as a JSON string in format <c>D</c>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The id to write.</param>
    /// <param name="options">The serializer options in use.</param>
    public override void Write(Utf8JsonWriter writer, TId value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
