using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Messaging;

namespace YAF.Testing;

/// <summary>
/// Compares the integration event contracts of a contracts project with its approved file, <c>contracts.approved.txt</c> by default, so that
/// a change of a contract is visible in review (<c>06</c> §2). Each member of each contract is one line,
/// <c>&lt;wire name&gt; | &lt;json name&gt; | &lt;json type&gt; | required or optional | classification</c>, ordered by wire name and then
/// by JSON name, and compared through <see cref="Approvals.Verify"/>.
/// </summary>
/// <remarks>
/// A contract is a type with <see cref="IntegrationEventAttribute"/>, of any visibility. Its members are its public instance properties
/// without <see cref="JsonIgnoreAttribute"/>; the JSON name is the <see cref="JsonPropertyNameAttribute"/> or the camelCase name. The JSON
/// type is <c>string</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>array&lt;…&gt;</c> or <c>object</c>, with the format in
/// parentheses where one is known: <c>string(uuid)</c> for a <see cref="Guid"/> or a typed id, <c>string(date-time)</c>,
/// <c>integer(int32)</c>, <c>string(enum)</c> and so on. A member of a nullable type is optional, every other one required. The
/// classification is the YAF one of the member (<c>Public</c>, <c>Internal</c>, <c>Personal(&lt;category&gt;)</c>, …) or
/// <c>unclassified</c>. Added lines are an additive change to accept; a changed or removed line breaks consumers and calls for a new
/// version of the contract (<c>…V2</c>) beside the old one. The test project must set
/// <c>&lt;DeterministicSourcePaths&gt;false&lt;/DeterministicSourcePaths&gt;</c>, as for <see cref="Approvals.Verify"/>.
/// </remarks>
/// <example>
/// <code>
/// [Fact]
/// public void Contracts_MatchTheApprovedFile() =>
///     ContractAssert.MatchesApproved([typeof(SessionPublishedV1).Assembly]);
/// </code>
/// </example>
public static class ContractAssert
{
    /// <summary>
    /// Asserts that the members of the integration event contracts declared in <paramref name="assemblies"/> equal the file
    /// <c>&lt;name&gt;.approved.txt</c> in the directory of the calling file.
    /// </summary>
    /// <param name="assemblies">The assemblies that hold the contracts. One without a contract adds nothing; an assembly given twice is read
    /// once.</param>
    /// <param name="name">The name of the approved file without <c>.approved.txt</c>.</param>
    /// <param name="path">Supplied by the compiler; do not pass it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="assemblies"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty or white space.</exception>
    /// <exception cref="YafAssertionException">As <see cref="Approvals.Verify"/>: the approved file is missing or differs, the received
    /// file is written and the message lists the added and removed lines.</exception>
    public static void MatchesApproved(IEnumerable<Assembly> assemblies, string name = "contracts", [CallerFilePath] string path = "")
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Approvals.Verify(Render(assemblies.Distinct().SelectMany(assembly => assembly.GetTypes())), name, path);
    }

    /// <summary>Writes one line per member of each type with <see cref="IntegrationEventAttribute"/>, ordered by wire name and JSON name,
    /// each ending in <c>\n</c>. Other types are left out.</summary>
    internal static string Render(IEnumerable<Type> types)
    {
        var nullability = new NullabilityInfoContext();
        var lines =
            from type in types
            let contract = type.GetCustomAttribute<IntegrationEventAttribute>()
            where contract is not null
            from property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            where property.GetIndexParameters().Length == 0 && property.GetCustomAttribute<JsonIgnoreAttribute>() is null
            let jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name)
            orderby contract.WireName, jsonName
            select $"{contract.WireName} | {jsonName} | {JsonType(property.PropertyType)} | {Presence(property, nullability)} | {Classification(property)}";

        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line).Append('\n');
        }

        return text.ToString();
    }

    private static string Presence(PropertyInfo property, NullabilityInfoContext nullability) =>
        Nullable.GetUnderlyingType(property.PropertyType) is not null || nullability.Create(property).ReadState == NullabilityState.Nullable
            ? "optional"
            : "required";

    // The type as System.Text.Json writes it with the options of 06 §5: enums as strings, a typed id as its guid.
    private static string JsonType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum)
        {
            return "string(enum)";
        }

        if (type == typeof(Guid) || typeof(ITypedId).IsAssignableFrom(type))
        {
            return "string(uuid)";
        }

        if (type == typeof(DateTimeOffset) || type == typeof(DateTime))
        {
            return "string(date-time)";
        }

        if (type == typeof(byte[]))
        {
            return "string(byte)";
        }

        return Type.GetTypeCode(type) switch
        {
            TypeCode.String or TypeCode.Char => "string",
            TypeCode.Boolean => "boolean",
            TypeCode.Byte => "integer(byte)",
            TypeCode.SByte => "integer(sbyte)",
            TypeCode.Int16 => "integer(int16)",
            TypeCode.UInt16 => "integer(uint16)",
            TypeCode.Int32 => "integer(int32)",
            TypeCode.UInt32 => "integer(uint32)",
            TypeCode.Int64 => "integer(int64)",
            TypeCode.UInt64 => "integer(uint64)",
            TypeCode.Single => "number(float)",
            TypeCode.Double => "number(double)",
            TypeCode.Decimal => "number(decimal)",
            _ when type == typeof(DateOnly) => "string(date)",
            _ when type == typeof(TimeOnly) => "string(time)",
            _ when type == typeof(TimeSpan) => "string(timespan)",
            _ when type.IsArray => $"array<{JsonType(type.GetElementType()!)}>",
            _ when type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type) && type.GetGenericArguments().Length == 1 =>
                $"array<{JsonType(type.GetGenericArguments()[0])}>",
            _ => "object",
        };
    }

    private static string Classification(PropertyInfo property) =>
        property.GetCustomAttribute<DataClassificationAttribute>() switch
        {
            null => "unclassified",
            PersonalDataAttribute personal => $"Personal({personal.Category})",
            SensitivePersonalDataAttribute sensitive => $"SensitivePersonal({sensitive.Category})",
            { Classification: { TaxonomyName: YafTaxonomy.Name } classification } => classification.Value,
            { Classification: var classification } => $"{classification.TaxonomyName}:{classification.Value}",
        };
}
