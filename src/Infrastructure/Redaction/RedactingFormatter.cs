using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using YAF.Application.Telemetry;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Redaction;

// Serializes an object to JSON and passes each value through the redactor of its classification (11 §2, §3): the member's, its type's and
// that of the object it sits in, combined, so that a combination is erased; a collection's applies to its elements. An enclosing
// classification only tightens: a Public or Internal one is not passed to the members below it. Without any, a number, boolean, date,
// enum or typed id is Internal and kept, and any other value is erased; so is anything deeper than MaxDepth.
internal sealed class RedactingFormatter(IRedactorProvider redactors) : IRedactingFormatter
{
    private const int MaxDepth = 16;

    public string Format(object value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, value, own: null, outer: null, depth: 0);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // own: the classification of the member or collection that holds the value; outer: the one of the object it sits in, if it redacts.
    private void Write(Utf8JsonWriter writer, object? value, DataClassificationSet? own, DataClassificationSet? outer, int depth)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        var type = value.GetType();
        var classification = Combine(Combine(own, ClassificationOf(type)), outer);
        if (IsScalar(value))
        {
            WriteScalar(writer, value, classification);
        }
        else if (depth >= MaxDepth)
        {
            writer.WriteStringValue(string.Empty);
        }
        else if (value is IEnumerable items)
        {
            writer.WriteStartArray();
            foreach (var item in items)
            {
                Write(writer, item, own: classification, outer: null, depth + 1);
            }

            writer.WriteEndArray();
        }
        else
        {
            writer.WriteStartObject();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.CanRead && property.GetIndexParameters().Length == 0)
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.GetValue(value), ClassificationOf(property), Tightening(classification), depth + 1);
                }
            }

            writer.WriteEndObject();
        }
    }

    private void WriteScalar(Utf8JsonWriter writer, object value, DataClassificationSet? classification)
    {
        if (classification is null)
        {
            if (IsInternalByDefault(value))
            {
                WriteAsIs(writer, value);
            }
            else
            {
                writer.WriteStringValue(string.Empty);
            }

            return;
        }

        var redactor = redactors.GetRedactor(classification);
        if (redactor is NullRedactor)
        {
            WriteAsIs(writer, value);
        }
        else
        {
            writer.WriteStringValue(redactor.Redact(Text(value)));
        }
    }

    private static void WriteAsIs(Utf8JsonWriter writer, object value)
    {
        switch (value)
        {
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case Enum:
                writer.WriteStringValue(value.ToString());
                break;
            case float or double when !double.IsFinite(Convert.ToDouble(value, CultureInfo.InvariantCulture)):
                writer.WriteStringValue(Text(value));
                break;
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                writer.WriteRawValue(Text(value));
                break;
            default:
                writer.WriteStringValue(Text(value));
                break;
        }
    }

    private static string Text(object value) => value switch
    {
        byte[] bytes => Convert.ToBase64String(bytes),
        ITypedId id => id.Value.ToString(),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static bool IsScalar(object value)
        => value is string or byte[] or ITypedId || value.GetType().IsPrimitive || value is decimal or Enum or DateTime or DateTimeOffset
            or DateOnly or TimeOnly or TimeSpan or Guid or Uri;

    // 11 §2: numeric, boolean, date, enum and typed-id members default to Internal.
    private static bool IsInternalByDefault(object value)
        => value is bool or byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal or Enum
            or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or ITypedId;

    private DataClassificationSet? Tightening(DataClassificationSet? classification)
        => classification is null || redactors.GetRedactor(classification) is NullRedactor ? null : classification;

    private static DataClassificationSet? Combine(DataClassificationSet? first, DataClassificationSet? second)
        => first is null ? second : second is null ? first : first.Union(second);

    private static DataClassificationSet? ClassificationOf(MemberInfo member)
    {
        var classifications = member.GetCustomAttributes<DataClassificationAttribute>(inherit: true)
            .Select(attribute => attribute.Classification)
            .ToArray();
        return classifications.Length == 0 ? null : new DataClassificationSet(classifications);
    }
}
