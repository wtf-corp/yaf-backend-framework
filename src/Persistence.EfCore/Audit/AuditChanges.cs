using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using YAF.Core.Classification;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Writes the <c>changes</c> of an audit row (<c>05</c> §7; <c>11</c> §2): a JSON object, member → <c>{old, new}</c>. An insert lists every
/// member with its new value, a delete every member with its old value, an update the modified members with both; the key is not listed, it
/// is the row's <c>entity_id</c>. A value is written as stored, after its converter. A <c>[SecretData]</c> member is listed by name only, as
/// an empty object; a protected member under its member's name with its stored ciphertext, never its clear value.
/// </summary>
internal static class AuditChanges
{
    private const string ProtectedSuffix = "Protected";

    /// <summary>The memento type of an entity as in field ids (<c>Speaker.IMemento</c>), or its class's name when it has none.</summary>
    public static string EntityName(Type entityType) => MementoOf(entityType) is { } memento ? SourceName(memento) : entityType.Name;

    public static string Of(EntityEntry entry)
    {
        var memento = MementoOf(entry.Metadata.ClrType);
        var properties = entry.Properties.Select(property => (Name: property.Metadata.Name, Entry: property))
            .Concat(entry.ComplexProperties.SelectMany(
                complex => complex.Properties,
                (complex, property) => (Name: $"{complex.Metadata.Name}.{property.Metadata.Name}", Entry: property)));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, property) in properties)
            {
                if (property.Metadata.IsPrimaryKey() || (entry.State == EntityState.Modified && !property.IsModified))
                {
                    continue;
                }

                var (member, isProtected) = MemberOf(memento, name);
                writer.WriteStartObject(isProtected ? member!.Name : name);
                if (member is null || !IsSecret(member))
                {
                    writer.WritePropertyName("old");
                    WriteValue(writer, property, entry.State == EntityState.Added ? null : property.OriginalValue);
                    writer.WritePropertyName("new");
                    WriteValue(writer, property, entry.State == EntityState.Deleted ? null : property.CurrentValue);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // The value as the column stores it: a typed id, value object or enumeration through its converter.
    private static void WriteValue(Utf8JsonWriter writer, PropertyEntry property, object? value)
    {
        var stored = value is null ? null : property.Metadata.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;
        if (stored is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsonSerializer.Serialize(writer, stored, stored.GetType());
        }
    }

    // The memento member a property stores, and whether the property is its protected column (<member>Protected); none for a column of
    // the data class's own, such as the version or a stamp.
    private static (PropertyInfo? Member, bool IsProtected) MemberOf(Type? memento, string property)
    {
        if (memento is null)
        {
            return (null, false);
        }

        if (property.EndsWith(ProtectedSuffix, StringComparison.Ordinal) && Find(memento, property[..^ProtectedSuffix.Length]) is { } member)
        {
            return (member, true);
        }

        return (Find(memento, property), false);
    }

    private static PropertyInfo? Find(Type memento, string name) => memento.GetInterfaces().Prepend(memento)
        .Select(type => type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)).FirstOrDefault(found => found is not null);

    // Classified secret on the member or on its type, which add up as in redaction.
    private static bool IsSecret(PropertyInfo member) => member.IsDefined(typeof(SecretDataAttribute), inherit: false)
        || (Nullable.GetUnderlyingType(member.PropertyType) ?? member.PropertyType).IsDefined(typeof(SecretDataAttribute), inherit: false);

    // The memento interface a data class implements: one of the app's interfaces deriving from IEntityMemento that no other one extends.
    private static Type? MementoOf(Type entityType)
    {
        var candidates = entityType.GetInterfaces()
            .Where(type => typeof(IEntityMemento).IsAssignableFrom(type) && type.Assembly != typeof(IEntityMemento).Assembly)
            .ToList();
        return candidates.FirstOrDefault(type => !candidates.Any(other => other != type && type.IsAssignableFrom(other)));
    }

    // The interface as written in source: with its containing types, without its namespace.
    private static string SourceName(Type type) => type.DeclaringType is { } outer ? $"{SourceName(outer)}.{type.Name}" : type.Name;
}
