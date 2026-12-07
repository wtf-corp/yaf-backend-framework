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
// classification only tightens: a Public or Internal one is not passed to the members below it. A dictionary's element, a KeyValuePair,
// is the element it is: its Key and Value take the collection's classification as their own (plan 0021, T4). Without any, a number,
// boolean, date, enum or typed id is Internal and kept, and any other value is erased; so is anything deeper than MaxDepth.
// It is finite and does not throw on what the value does (plan 0021, T3): a reference already on the path being written is erased,
// which ends a cycle; a getter that throws erases its member, and a scalar whose text fails (a typed id, IFormattable or ToString
// written by an app) is erased (plan 0022, T3); a collection is written up to MaxElements elements, or up to where its enumerator
// throws; a whole value is written up to MaxValues values, and past them each value is erased without its getter being called and no
// collection is enumerated further. Nothing of a caught exception is written. OutOfMemoryException is not caught, nor is a failure of
// the redactor: the callers guard against that.
internal sealed class RedactingFormatter(IRedactorProvider redactors) : IRedactingFormatter
{
    private const int MaxDepth = 16;
    private const int MaxElements = 1_000;
    private const int MaxValues = 10_000;

    public string Format(object value)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, value, own: null, outer: null, depth: 0, new Walk());
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // own: the classification of the member or collection that holds the value; outer: the one of the object it sits in, if it redacts.
    private void Write(Utf8JsonWriter writer, object? value, DataClassificationSet? own, DataClassificationSet? outer, int depth, Walk walk)
    {
        if (walk.Spent)
        {
            writer.WriteStringValue(string.Empty);
            return;
        }

        walk.Written++;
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
        else if (depth >= MaxDepth || !walk.Path.Add(value))
        {
            writer.WriteStringValue(string.Empty);
        }
        else
        {
            if (value is IEnumerable items)
            {
                WriteItems(writer, items, classification, depth, walk);
            }
            else
            {
                WriteMembers(writer, value, type, classification, depth, walk);
            }

            walk.Path.Remove(value);
        }
    }

    private void WriteItems(Utf8JsonWriter writer, IEnumerable items, DataClassificationSet? classification, int depth, Walk walk)
    {
        writer.WriteStartArray();
        IEnumerator? enumerator = null;
        try
        {
            enumerator = items.GetEnumerator();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The array stays empty.
        }

        for (var count = 0; enumerator is not null && count < MaxElements && !walk.Spent && TryNext(enumerator, out var item); count++)
        {
            Write(writer, item, own: classification, outer: null, depth + 1, walk);
        }

        try
        {
            (enumerator as IDisposable)?.Dispose();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // What was written stands.
        }

        writer.WriteEndArray();
    }

    private static bool TryNext(IEnumerator enumerator, out object? item)
    {
        try
        {
            if (enumerator.MoveNext())
            {
                item = enumerator.Current;
                return true;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The array closes where the enumerator failed.
        }

        item = null;
        return false;
    }

    private void WriteMembers(Utf8JsonWriter writer, object value, Type type, DataClassificationSet? classification, int depth, Walk walk)
    {
        writer.WriteStartObject();
        var pair = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.CanRead && property.GetIndexParameters().Length == 0)
            {
                writer.WritePropertyName(property.Name);
                if (walk.Spent)
                {
                    writer.WriteStringValue(string.Empty);
                    continue;
                }

                object? member;
                try
                {
                    member = property.GetValue(value, BindingFlags.DoNotWrapExceptions, binder: null, index: null, culture: null);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    writer.WriteStringValue(string.Empty);
                    continue;
                }

                var own = pair ? classification : ClassificationOf(property);
                Write(writer, member, own, pair ? null : Tightening(classification), depth + 1, walk);
            }
        }

        writer.WriteEndObject();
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
            var text = Text(value);
            writer.WriteStringValue(text is null ? string.Empty : redactor.Redact(text));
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
                writer.WriteStringValue(Text(value) ?? string.Empty);
                break;
            case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal
                when Text(value) is { } number:
                writer.WriteRawValue(number);
                break;
            default:
                writer.WriteStringValue(Text(value) ?? string.Empty);
                break;
        }
    }

    // The value's text, or null where producing it threw: the caller then writes an erased value.
    private static string? Text(object value)
    {
        try
        {
            return value switch
            {
                byte[] bytes => Convert.ToBase64String(bytes),
                ITypedId id => id.Value.ToString(),
                IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty,
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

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

    // The state of one call to Format: the references on the path being written and the number of values written.
    private sealed class Walk
    {
        public HashSet<object> Path { get; } = new(ReferenceEqualityComparer.Instance);

        public int Written { get; set; }

        public bool Spent => Written >= MaxValues;
    }
}
