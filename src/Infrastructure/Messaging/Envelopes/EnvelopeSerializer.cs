using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Envelopes;

// Writes and reads the envelope in CloudEvents structured JSON mode (06 §5; research §1). The event is the data, written with the
// source-generated JsonSerializerContext of its contracts assembly and the options of 06 §5: camelCase, enums as strings, UTC ISO 8601 with
// milliseconds, unknown members ignored, every member of a type that is not nullable required and never null. No
// reflection-based metadata is used.
internal sealed class EnvelopeSerializer(IntegrationEventRegistry registry)
{
    private const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private readonly ConcurrentDictionary<Type, JsonTypeInfo> _payloads = new();

    public byte[] Write(Envelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("specversion", "1.0");
            writer.WriteString("id", envelope.Id.ToString());
            writer.WriteString("source", envelope.Source);
            writer.WriteString("type", envelope.Type);
            writer.WriteString("time", envelope.Time.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
            writer.WriteString("datacontenttype", envelope.DataContentType);
            WriteIfSet(writer, "subject", envelope.Subject);
            WriteIfSet(writer, "traceparent", envelope.TraceParent);
            WriteIfSet(writer, "tracestate", envelope.TraceState);
            writer.WriteString("yaftenant", envelope.TenantId.ToString());
            WriteIfSet(writer, "yafinitiator", envelope.Initiator is { } initiator ? $"{KindName(initiator.Kind)}:{initiator.Id}" : null);
            writer.WriteString("yafcorrelation", envelope.CorrelationId.ToString());
            WriteIfSet(writer, "yafpartition", envelope.PartitionKey);
            writer.WritePropertyName("data");
            JsonSerializer.Serialize(writer, envelope.Data, Payload(envelope.Data.GetType()));
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    // False with the reason when the bytes are not an envelope of a registered event type; the reason names attributes and the type, never
    // a value or a JSON path, whose segments are keys of the body (12 §2).
    public bool TryRead(ReadOnlySpan<byte> json, [NotNullWhen(true)] out Envelope? envelope, [NotNullWhen(false)] out string? error)
    {
        envelope = null;
        string? type = null;
        try
        {
            using var document = JsonDocument.Parse(json.ToArray());
            var root = document.RootElement;
            type = root.ValueKind == JsonValueKind.Object ? Text(root, "type") : null;
            var initiator = type is not null && Text(root, "yafinitiator") is { } text ? Initiator(text) : null;
            if (type is null
                || Text(root, "specversion") != "1.0"
                || !MessageId.TryParse(Text(root, "id"), CultureInfo.InvariantCulture, out var id)
                || Text(root, "source") is not { Length: > 0 } source
                || !DateTimeOffset.TryParse(Text(root, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var time)
                || !TenantId.TryParse(Text(root, "yaftenant"), CultureInfo.InvariantCulture, out var tenant)
                || !CorrelationId.TryParse(Text(root, "yafcorrelation"), CultureInfo.InvariantCulture, out var correlation)
                || (initiator is null && root.TryGetProperty("yafinitiator", out _)))
            {
                error = "The envelope is not a CloudEvents 1.0 event with id, source, type, time, yaftenant and yafcorrelation, or one of those "
                    + "or yafinitiator is malformed.";
                return false;
            }

            if (!registry.TryFind(type, out var entry))
            {
                error = $"The envelope's type {type} is not a registered integration event type.";
                return false;
            }

            var data = root.TryGetProperty("data", out var element) ? element.Deserialize(Payload(entry.Type)) : null;
            envelope = new Envelope(id, source, type, time, tenant, correlation, data ?? throw new JsonException(null, "$.data", null, null))
            {
                DataContentType = Text(root, "datacontenttype") ?? Envelope.JsonContentType,
                Subject = Text(root, "subject"),
                TraceParent = Text(root, "traceparent"),
                TraceState = Text(root, "tracestate"),
                Initiator = initiator,
                PartitionKey = Text(root, "yafpartition"),
            };
            error = null;
            return true;
        }
        catch (JsonException)
        {
            // Once the type is known, only binding the data throws.
            error = type is null ? "The envelope is not JSON." : $"The data of {type} does not bind.";
            return false;
        }
    }

    private static void WriteIfSet(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string KindName(PrincipalKind kind) => JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());

    // <kind>:<id>, such as user:0192…; null when the text is not of that form.
    private static PrincipalRef? Initiator(string text) => Enum.GetValues<PrincipalKind>()
        .Where(kind => text.StartsWith(KindName(kind) + ":", StringComparison.Ordinal))
        .Select(kind => UserId.TryParse(text[(KindName(kind).Length + 1)..], CultureInfo.InvariantCulture, out var id) ? new PrincipalRef(kind, id) : null)
        .FirstOrDefault(initiator => initiator is not null);

    // The metadata of an event type, from the JsonSerializerContext types of its assembly; created once per type.
    private JsonTypeInfo Payload(Type type) => _payloads.GetOrAdd(type, static type =>
    {
        var contexts = type.Assembly.GetTypes()
            .Where(candidate => !candidate.IsAbstract && candidate.IsSubclassOf(typeof(JsonSerializerContext)))
            .Select(context => (IJsonTypeInfoResolver)Activator.CreateInstance(context)!)
            .ToArray();
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,

            // A member whose type is not nullable, a reference type included, refuses an explicit null as well as a missing value.
            RespectNullableAnnotations = true,
            TypeInfoResolver = JsonTypeInfoResolver.Combine(contexts).WithAddedModifier(RequireNonNullable),
            Converters = { new JsonStringEnumConverter(), new UtcMillisecondsConverter(), new TypedIdConverterFactory() },
        };
        return options.TryGetTypeInfo(type, out var info)
            ? info
            : throw new InvalidOperationException(
                $"No JsonSerializerContext of assembly {type.Assembly.GetName().Name} declares integration event type {type}: add "
                + $"[JsonSerializable(typeof({type.Name}))] to the contracts assembly's context.");
    });

    // Strict on required members (06 §5): a member whose type is not nullable must be present.
    internal static void RequireNonNullable(JsonTypeInfo info)
    {
        foreach (var property in info.Kind == JsonTypeInfoKind.Object ? info.Properties : [])
        {
            property.IsRequired |= !property.IsSetNullable && (property.Set is not null || property.AssociatedParameter is not null);
        }
    }

    // Gives a typed id the converter its generated part declares. The System.Text.Json generator does not see what another generator adds to
    // a type of the same assembly, so for an id declared beside its context the metadata is that of an object without members.
    internal sealed class TypedIdConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsAssignableTo(typeof(ITypedId)) && ConverterType(typeToConvert) is not null;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(ConverterType(typeToConvert)!)!;

        private static Type? ConverterType(Type type) => type.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType;
    }

    internal sealed class UtcMillisecondsConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDateTimeOffset();

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.UtcDateTime.ToString(TimeFormat, CultureInfo.InvariantCulture));
    }
}
