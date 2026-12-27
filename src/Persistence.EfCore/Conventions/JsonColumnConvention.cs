using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;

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

            if (NeedsProtection(clrType, member))
            {
                throw new InvalidOperationException(
                    $"The member '{clrType.Name}.{member.Name}' is marked [{nameof(JsonColumnAttribute)}], but its classification needs protection at "
                    + "rest and a jsonb column stores it in clear: remove the marker, or store the member as a protected column.");
            }

            var json = (IJsonMapping)Activator.CreateInstance(typeof(JsonMapping<>).MakeGenericType(member.PropertyType))!;
            var property = entityTypeBuilder.Property(member, fromDataAnnotation: true)
                ?? throw new InvalidOperationException($"The member '{clrType.Name}.{member.Name}' marked [{nameof(JsonColumnAttribute)}] cannot be mapped.");
            property.HasConversion(json.Converter, fromDataAnnotation: true);
            property.HasValueComparer(json.Comparer, fromDataAnnotation: true);
            property.HasColumnType("jsonb", fromDataAnnotation: true);
        }
    }

    // Fails closed: any classification that the field protector would encrypt, on the member, on its type or on the member of the same name of
    // an interface the class implements (the memento's), or a member the class stores protected.
    private static bool NeedsProtection(Type clrType, PropertyInfo member)
    {
        var declarations = clrType.GetInterfaces()
            .Select(contract => contract.GetProperty(member.Name))
            .OfType<PropertyInfo>()
            .Prepend(member)
            .ToList();
        bool Has(Type attribute) => member.PropertyType.IsDefined(attribute, inherit: true)
            || declarations.Any(declaration => declaration.IsDefined(attribute, inherit: true));

        return Has(typeof(SecretDataAttribute))
            || Has(typeof(SensitivePersonalDataAttribute))
            || (Has(typeof(PersonalDataAttribute)) && !Has(typeof(StoredInClearAttribute)))
            || (typeof(IProtectedData).IsAssignableFrom(clrType) && clrType.GetProperty(member.Name + "Protected") is not null);
    }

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
