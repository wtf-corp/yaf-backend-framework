using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Writes the <c>changes</c> of an audit row (<c>05</c> §7; <c>11</c> §2, §5): a JSON object, member → <c>{old, new}</c>. An insert lists
/// every member with its new value, a delete every member with its old value, an update the modified members with both; the key is not
/// listed, it is the row's <c>entity_id</c>. A value is written as stored, after its converter. A <c>[SecretData]</c> member is listed by
/// name only, as an empty object; a protected member under its member's name with its stored ciphertext, never its clear value; its hash
/// column is not listed. A <c>[StoredInClear]</c> member is encrypted for the audit row: its value's JSON text, as UTF-8, is sealed by the
/// field protector under the member's field id with the audit row's id as the row id, so with the subject key of an
/// <see cref="IDataSubjectOwnedMemento"/> and with the <c>encryption</c> ring otherwise (plan 0023, T39). A complex member stored in clear
/// is sealed the same way as one value under its member's name: the JSON object of its components' stored values (plan 0024, T12).
/// </summary>
/// <remarks>
/// The protected and hash columns are those of the fields <see cref="IProtectedData.ProtectedFields"/> lists, found by field id. The
/// values to seal are this object's own <see cref="IProtectedData"/> fields, an old and a new one per member; <see cref="ToJson"/> writes
/// the changes once they are sealed.
/// </remarks>
internal sealed class AuditChanges : IProtectedData
{
    private const string StoredColumnSuffix = "Protected";
    private const string HashColumnSuffix = "Hash";

    private readonly List<Change> _changes = [];
    private readonly List<ProtectedField> _fields = [];
    private readonly List<byte[]?> _clear = [];
    private readonly List<string?> _stored = [];

    private AuditChanges(Guid rowId, DataSubjectId? dataSubject)
    {
        RowId = rowId;
        DataSubject = dataSubject;
    }

    public IReadOnlyList<ProtectedField> ProtectedFields => _fields;

    public Guid RowId { get; }

    public DataSubjectId? DataSubject { get; }

    /// <summary>The memento type of an entity as in field ids (<c>Speaker.IMemento</c>), or its class's name when it has none.</summary>
    public static string EntityName(Type entityType) => MementoOf(entityType) is { } memento ? SourceName(memento) : entityType.Name;

    /// <summary>The changes of the entry for the audit row <paramref name="rowId"/>; members stored in clear wait to be sealed.</summary>
    public static AuditChanges Of(EntityEntry entry, Guid rowId)
    {
        var memento = MementoOf(entry.Metadata.ClrType);
        var owned = entry.Entity as IDataSubjectOwnedMemento;
        var changes = new AuditChanges(rowId, owned is null ? null : DataSubjectId.From(owned.DataSubjectId));
        var columns = ProtectedColumns(entry.Entity as IProtectedData, memento);
        var properties = entry.Properties.Select(property => new Value(property.Metadata.Name, [property], Composite: false))
            .Concat(entry.ComplexProperties.SelectMany(complex => IsStoredInClear(memento, complex.Metadata.Name)
                ? [new Value(complex.Metadata.Name, [.. complex.Properties], Composite: true)]
                : complex.Properties.Select(property => new Value($"{complex.Metadata.Name}.{property.Metadata.Name}", [property], Composite: false))));
        foreach (var (name, parts, composite) in properties)
        {
            if (parts.Any(part => part.Metadata.IsPrimaryKey()) || (entry.State == EntityState.Modified && !parts.Any(part => part.IsModified)))
            {
                continue;
            }

            var old = entry.State == EntityState.Added ? null : Stored(parts, composite, original: true);
            var current = entry.State == EntityState.Deleted ? null : Stored(parts, composite, original: false);
            if (columns.TryGetValue(name, out var column))
            {
                if (!column.IsHash)
                {
                    changes._changes.Add(new Change(column.Member.Name, IsSecret(column.Member), old, current, Sealed: null));
                }

                continue;
            }

            var member = memento is null ? null : Find(memento, name);
            if (member is not null && member.IsDefined(typeof(StoredInClearAttribute), inherit: false))
            {
                var protection = owned is null ? FieldProtection.KeyRing : FieldProtection.SubjectKey;
                changes._changes.Add(new Change(name, Secret: false, null, null, changes._fields.Count));
                changes.AddField(new ProtectedField(FieldId(member), protection, Searchable: false), old);
                changes.AddField(new ProtectedField(FieldId(member), protection, Searchable: false), current);
            }
            else
            {
                changes._changes.Add(new Change(name, member is not null && IsSecret(member), old, current, Sealed: null));
            }
        }

        return changes;
    }

    /// <summary>Writes the changes; a member stored in clear with the text the field protector sealed. Clears the clear values.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var change in _changes)
            {
                writer.WriteStartObject(change.Name);
                if (change.Sealed is { } field)
                {
                    WriteSealed(writer, "old", field);
                    WriteSealed(writer, "new", field + 1);
                }
                else if (!change.Secret)
                {
                    writer.WritePropertyName("old");
                    WriteValue(writer, change.Old);
                    writer.WritePropertyName("new");
                    WriteValue(writer, change.New);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        foreach (var clear in _clear)
        {
            CryptographicOperations.ZeroMemory(clear);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public byte[]? GetClear(int field) => _clear[field];

    public void SetClear(int field, byte[]? value) => _clear[field] = value;

    public string? GetStored(int field) => _stored[field];

    public void SetStored(int field, string? value) => _stored[field] = value;

    public string? GetHash(int field)
    {
        _ = _fields[field];
        return null;
    }

    public void SetHash(int field, string? value)
    {
        _ = _fields[field];
        if (value is not null)
        {
            throw new InvalidOperationException("A value of an audit row is not searchable and has no hash.");
        }
    }

    public void MarkErased() => throw new InvalidOperationException("The values of an audit row are sealed, not read.");

    private void AddField(ProtectedField field, object? stored)
    {
        _fields.Add(field);
        _clear.Add(stored is null ? null : JsonSerializer.SerializeToUtf8Bytes(stored, stored.GetType()));
        _stored.Add(null);
    }

    // A value is sealed before it is written: a clear value never is.
    private void WriteSealed(Utf8JsonWriter writer, string name, int field)
    {
        if (_clear[field] is not null && _stored[field] is null)
        {
            throw new InvalidOperationException($"The value of {_fields[field].FieldId} for the audit row was not sealed.");
        }

        writer.WriteString(name, _stored[field]);
    }

    // The value as its columns store it, the old or the current one: one column's value, or, for a complex member stored in clear, an object
    // of its components' values by name, null when every component is null.
    private static object? Stored(IReadOnlyList<PropertyEntry> parts, bool composite, bool original)
    {
        if (!composite)
        {
            return Stored(parts[0], original ? parts[0].OriginalValue : parts[0].CurrentValue);
        }

        var components = parts.ToDictionary(
            part => part.Metadata.Name,
            part => Stored(part, original ? part.OriginalValue : part.CurrentValue),
            StringComparer.Ordinal);
        return components.Values.All(component => component is null) ? null : components;
    }

    // The value as the column stores it: a typed id, value object or enumeration through its converter.
    private static object? Stored(PropertyEntry property, object? value)
        => value is null ? null : property.Metadata.GetTypeMapping().Converter is { } converter ? converter.ConvertToProvider(value) : value;

    // Whether the memento member of a complex property is stored in clear.
    private static bool IsStoredInClear(Type? memento, string name)
        => memento is not null && Find(memento, name) is { } member && member.IsDefined(typeof(StoredInClearAttribute), inherit: false);

    private static void WriteValue(Utf8JsonWriter writer, object? stored)
    {
        if (stored is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsonSerializer.Serialize(writer, stored, stored.GetType());
        }
    }

    // The stored and hash columns of the fields the data lists, by column name, with the member each belongs to; the field of a member is
    // found by its field id, and its columns are the ones the generator gives it (<member>Protected, and <member>Hash when searchable).
    private static Dictionary<string, (PropertyInfo Member, bool IsHash)> ProtectedColumns(IProtectedData? data, Type? memento)
    {
        var columns = new Dictionary<string, (PropertyInfo, bool)>(StringComparer.Ordinal);
        if (data is null || memento is null)
        {
            return columns;
        }

        var fields = data.ProtectedFields.ToDictionary(field => field.FieldId, StringComparer.Ordinal);
        foreach (var member in memento.GetInterfaces().Prepend(memento).SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)))
        {
            if (fields.TryGetValue(FieldId(member), out var field))
            {
                columns[member.Name + StoredColumnSuffix] = (member, false);
                if (field.Searchable)
                {
                    columns[member.Name + HashColumnSuffix] = (member, true);
                }
            }
        }

        return columns;
    }

    // The field id of a memento member as the generator gives it: its [FieldId] pin, or the declaring interface as in source and its name.
    private static string FieldId(PropertyInfo member)
        => member.GetCustomAttribute<FieldIdAttribute>(inherit: false)?.Id ?? $"{SourceName(member.DeclaringType!)}.{member.Name}";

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

    // One member of the changes: its old and new stored values, or, when Sealed is set, the positions of its old and new sealed fields.
    private sealed record Change(string Name, bool Secret, object? Old, object? New, int? Sealed);

    // One value of the entry by the name it is listed under: a column, or the components of a complex member stored in clear, as one value.
    private sealed record Value(string Name, IReadOnlyList<PropertyEntry> Parts, bool Composite);
}
