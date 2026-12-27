using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;

namespace YAF.Persistence.EfCore.Conventions;

/// <summary>
/// Maps each <see cref="JsonColumnAttribute"/> member of an entity type as it is added (<c>05</c> §2, §10): a <c>jsonb</c> column with a
/// converter to camelCase JSON and a comparer of the JSON texts, configured as from a data annotation, so that it wins over the navigation EF
/// Core would make of a member whose type is a class. It refuses a member that needs protection at rest, since the column holds it in clear.
/// </summary>
internal sealed class JsonColumnConvention : IEntityTypeAddedConvention
{
    public void ProcessEntityTypeAdded(IConventionEntityTypeBuilder entityTypeBuilder, IConventionContext<IConventionEntityTypeBuilder> context)
    {
        var clrType = entityTypeBuilder.Metadata.ClrType;
        foreach (var member in clrType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!member.IsDefined(typeof(JsonColumnAttribute), inherit: true))
            {
                continue;
            }

            if (Refusal(clrType, member) is { } reason)
            {
                throw new InvalidOperationException(
                    $"The member '{clrType.Name}.{member.Name}' is marked [{nameof(JsonColumnAttribute)}], but {reason}, and a jsonb column stores "
                    + "it in clear: remove the marker, or store the member as a protected column.");
            }

            var json = (IJsonMapping)Activator.CreateInstance(typeof(JsonMapping<>).MakeGenericType(member.PropertyType))!;
            var property = entityTypeBuilder.Property(member, fromDataAnnotation: true)
                ?? throw new InvalidOperationException($"The member '{clrType.Name}.{member.Name}' marked [{nameof(JsonColumnAttribute)}] cannot be mapped.");
            property.HasConversion(json.Converter, fromDataAnnotation: true);
            property.HasValueComparer(json.Comparer, fromDataAnnotation: true);
            property.HasColumnType("jsonb", fromDataAnnotation: true);
        }
    }

    // Fails closed: why the member cannot be stored in clear, or null. Any classification the field protector would encrypt, on the member, on
    // the member of the same name of an interface the class implements (the memento's), or anywhere in what the serializer writes; or a part
    // whose stored form the declaration does not show. [StoredInClear] covers personal data, never secret or sensitive data; when the member
    // has a memento member, only the memento member's marker counts, since the audit trail reads it there.
    private static string? Refusal(Type clrType, PropertyInfo member)
    {
        var mementoMembers = clrType.GetInterfaces()
            .Select(contract => contract.GetProperty(member.Name))
            .OfType<PropertyInfo>()
            .ToList();
        var found = mementoMembers.Prepend(member).SelectMany(Classifications).ToList();
        var undeclared = false;
        Collect(member.PropertyType, found, ref undeclared, []);
        var markers = mementoMembers.Count > 0 ? mementoMembers : [member];

        return undeclared ? "what it stores is not known from its declaration (object, JSON content, an open type, extension data or a converter)"
            : found.Any(attribute => attribute is not PersonalDataAttribute)
                || (found.Count > 0 && !markers.Any(marker => marker.IsDefined(typeof(StoredInClearAttribute), inherit: true)))
                ? "its classification needs protection at rest"
                : null;
    }

    // Walks the type as the serializer writes it, each type once: its own classification and that of each written member, its declared derived
    // types, the base interfaces of an interface, its members, keys and elements; the classifications of the interfaces it implements and of
    // their members of the same name as a written member. Sets undeclared when a part's stored form is not known from its
    // declaration, or the serializer cannot describe it.
    private static void Collect(Type type, List<DataClassificationAttribute> found, ref bool undeclared, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!visited.Add(type))
        {
            return;
        }

        // The interfaces a type implements are read for their classifications only, not as parts: YAF classifies on the memento interface.
        var contracts = type.GetInterfaces();
        found.AddRange(contracts.Prepend(type).SelectMany(Classifications));
        foreach (var contract in type.IsInterface ? contracts : [])
        {
            Collect(contract, found, ref undeclared, visited);
        }

        JsonTypeInfo info;
        try
        {
            info = JsonSerializerOptions.Web.GetTypeInfo(type);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
        {
            undeclared = true;
            return;
        }

        undeclared |= !IsDeclared(info);
        foreach (var derived in info.PolymorphismOptions?.DerivedTypes ?? [])
        {
            Collect(derived.DerivedType, found, ref undeclared, visited);
        }

        foreach (var property in info.Properties.Where(property => property.Get is not null))
        {
            var name = (property.AttributeProvider as MemberInfo)?.Name ?? property.Name;
            found.AddRange(Classifications(property.AttributeProvider));
            found.AddRange(Classifications(property.AssociatedParameter?.AttributeProvider));
            found.AddRange(contracts.Select(contract => contract.GetProperty(name)).SelectMany(Classifications));
            undeclared |= property.IsExtensionData || property.CustomConverter is { } converter && !IsKnown(converter.GetType());
            Collect(property.PropertyType, found, ref undeclared, visited);
        }

        foreach (var part in new[] { info.KeyType, info.ElementType }.OfType<Type>())
        {
            Collect(part, found, ref undeclared, visited);
        }
    }

    // Whether the serializer writes of the type only what its declaration shows: no open content, no abstract type or interface without
    // declared derived types, and no converter but those of the serializer itself, of Enumeration and of typed ids.
    private static bool IsDeclared(JsonTypeInfo info) =>
        info.Type != typeof(object) && info.Type != typeof(JsonElement) && info.Type != typeof(JsonDocument) && !info.Type.IsAssignableTo(typeof(JsonNode))
        && !(info.Kind == JsonTypeInfoKind.Object && (info.Type.IsAbstract || info.Type.IsInterface) && info.PolymorphismOptions is null)
        && (IsKnown(info.Converter.GetType()) || info.Type.IsAssignableTo(typeof(ITypedId)));

    private static bool IsKnown(Type converter) =>
        converter.Assembly == typeof(JsonSerializer).Assembly || converter.Assembly == typeof(EnumerationJsonConverterFactory).Assembly;

    // Attribute.GetCustomAttributes follows an overridden property to its base declarations; PropertyInfo.GetCustomAttributes does not.
    private static IEnumerable<DataClassificationAttribute> Classifications(ICustomAttributeProvider? provider)
        => (provider is MemberInfo member
                ? Attribute.GetCustomAttributes(member, typeof(DataClassificationAttribute), inherit: true)
                : provider?.GetCustomAttributes(typeof(DataClassificationAttribute), inherit: true) ?? [])
            .OfType<DataClassificationAttribute>()
            .Where(attribute => attribute.Classification != YafTaxonomy.Public && attribute.Classification != YafTaxonomy.Internal);

    private interface IJsonMapping
    {
        ValueConverter Converter { get; }

        ValueComparer Comparer { get; }
    }

    // The converter and comparer of one member type. The comparer's snapshot is a copy read back from the JSON, so a change made inside the
    // current value is seen.
    private sealed class JsonMapping<T> : IJsonMapping
    {
        public ValueConverter Converter { get; } = new ValueConverter<T, string>(value => Write(value), json => Read(json));

        public ValueComparer Comparer { get; } = new ValueComparer<T>(
            (left, right) => string.Equals(Write(left), Write(right), StringComparison.Ordinal),
            value => StringComparer.Ordinal.GetHashCode(Write(value)),
            value => Read(Write(value)));

        private static string Write(T? value) => JsonSerializer.Serialize(value, JsonSerializerOptions.Web);

        private static T Read(string json) => JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web)!;
    }
}
