using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Decides which memento members are stored protected (05 §6, 02 §11): a member classified <c>[SecretData]</c>,
/// <c>[SensitivePersonalData]</c> or <c>[PersonalData]</c>, on itself or on its type, unless it is only <c>[PersonalData]</c> and marked
/// <c>[StoredInClear]</c>. The classifications of the member and of its type add up, as in redaction. Writes the <c>IProtectedData</c>
/// implementation that describes those members to the field protector.
/// </summary>
internal static class ProtectedMembers
{
    /// <summary>
    /// The file-local helper of the generated conversions: the value object a factory made from the clear text, or a
    /// <c>CorruptStateException</c> when it made none, as for a plain column.
    /// </summary>
    public const string Restore = """

        file static class ProtectedClear
        {
            public static T Restore<T>(global::YAF.Core.Results.Result<T> restored) => restored.IsSuccess
                ? restored.Value
                : throw new global::YAF.Domain.Mementos.CorruptStateException($"A protected {typeof(T).Name} is not valid: {restored.FirstError.Code}.");
        }

        """;

    private const string Secret = "YAF.Core.Classification.SecretDataAttribute";

    private const string SensitivePersonal = "YAF.Core.Classification.SensitivePersonalDataAttribute";

    private const string Personal = "YAF.Core.Classification.PersonalDataAttribute";

    private const string StoredInClear = "YAF.Core.Classification.StoredInClearAttribute";

    private const string Searchable = "YAF.Core.Classification.SearchableAttribute";

    private const string FieldIdPin = "YAF.Core.Classification.FieldIdAttribute";

    private const string DataSubjectOwned = "YAF.Domain.Mementos.IDataSubjectOwnedMemento";

    private const string Protection = "global::YAF.Application.Security.Protection";

    private const string EmailAddress = "global::YAF.Domain.ValueObjects.EmailAddress";

    private const string Currency = "global::YAF.Domain.ValueObjects.Currency";

    private const string Percentage = "global::YAF.Domain.ValueObjects.Percentage";

    // The interface as written in source: with its containing types, without its namespace.
    private static readonly SymbolDisplayFormat s_sourceName = new(typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes);

    /// <summary>The interface a data class with protected members implements.</summary>
    public static string Interface => Protection + ".IProtectedData";

    /// <summary>Whether the member is stored as ciphertext instead of a plain column.</summary>
    public static bool IsProtected(IPropertySymbol property)
    {
        var classifications = Classifications(property);
        if (classifications.Contains(Secret) || classifications.Contains(SensitivePersonal))
        {
            return true;
        }

        return classifications.Contains(Personal) && !classifications.Contains(StoredInClear);
    }

    /// <summary>Whether the protected member also gets a lookup hash column.</summary>
    public static bool IsSearchable(IPropertySymbol property) => property.GetAttributes().Any(attribute => Name(attribute) == Searchable);

    /// <summary>Whether the member is <c>IDataSubjectOwnedMemento.IsErased</c>, which the persistence layer sets and no column holds.</summary>
    public static bool IsErasedFlag(IPropertySymbol property) =>
        property.Name == "IsErased" && property.ContainingType.ToDisplayString() == DataSubjectOwned;

    /// <summary>
    /// The members of the <c>IProtectedData</c> implementation of a data class (05 §6), for its protected members in the order given, which
    /// is the order of the fields. A field's id is its <c>[FieldId]</c> pin, or the interface that declares the member as written in source
    /// (<c>Speaker.IMemento</c>) and the member's name. Its key is the data subject's for a personal or sensitive member of an
    /// <c>IDataSubjectOwnedMemento</c>, the key ring's otherwise. The clear value is converted to UTF-8 bytes and back; a member of a type
    /// with no conversion throws <see cref="NotSupportedException"/> (YAF5002 reports it).
    /// </summary>
    public static string Implementation(INamedTypeSymbol memento, IReadOnlyList<IPropertySymbol> members)
    {
        var owned = MementoDataGenerator.Is(memento, DataSubjectOwned);
        var fields = new StringBuilder();
        var getClear = new StringBuilder();
        var setClear = new StringBuilder();
        var getStored = new StringBuilder();
        var setStored = new StringBuilder();
        var getHash = new StringBuilder();
        var setHash = new StringBuilder();
        for (var field = 0; field < members.Count; field++)
        {
            var property = members[field];
            var member = "this." + property.Name;
            var searchable = IsSearchable(property);
            var subjectKey = owned && !Classifications(property).Contains(Secret);
            var (getValue, setValue) = Conversion(property.Type, member, property.Name);

            // "\n" rather than AppendLine, so that the generated text is the same on every operating system.
            fields.Append("        new(").Append(SymbolDisplay.FormatLiteral(FieldId(property), quote: true))
                .Append(", ").Append(Protection).Append(subjectKey ? ".FieldProtection.SubjectKey, " : ".FieldProtection.KeyRing, ")
                .Append(searchable ? "true" : "false").Append("),\n");
            getClear.Append("            ").Append(field).Append(" => ").Append(getValue).Append(",\n");
            setClear.Append("            case ").Append(field).Append(":\n                ").Append(setValue).Append(";\n                break;\n");
            getStored.Append("            ").Append(field).Append(" => ").Append(member).Append("Protected,\n");
            setStored.Append("            case ").Append(field).Append(":\n                ").Append(member).Append("Protected = value;\n                break;\n");
            getHash.Append("            ").Append(field).Append(" => ").Append(searchable ? member + "Hash" : "null").Append(",\n");
            setHash.Append("            case ").Append(field).Append(":\n").Append(searchable
                    ? $"                {member}Hash = value;\n"
                    : $"                if (value is not null)\n                {{\n                    throw new global::System.InvalidOperationException(\"{property.Name} is not searchable and has no hash.\");\n                }}\n\n")
                .Append("                break;\n");
        }

        var dataSubject = owned
            ? "global::YAF.Core.Ids.DataSubjectId.From(((global::YAF.Domain.Mementos.IDataSubjectOwnedMemento)this).DataSubjectId)"
            : "null";
        var markErased = owned
            ? "((global::YAF.Domain.Mementos.IDataSubjectOwnedMemento)this).IsErased = true"
            : "throw new global::System.InvalidOperationException(\"The data has no data subject whose key could be destroyed.\")";
        const string OutOfRange = "throw new global::System.ArgumentOutOfRangeException(nameof(field))";
        return $$"""
                private static readonly global::System.Collections.Generic.IReadOnlyList<{{Protection}}.ProtectedField> s_protectedFields =
                [
            {{fields}}    ];

                /// <inheritdoc/>
                global::System.Collections.Generic.IReadOnlyList<{{Protection}}.ProtectedField> {{Interface}}.ProtectedFields => s_protectedFields;

                /// <inheritdoc/>
                global::System.Guid {{Interface}}.RowId => ((global::YAF.Domain.Mementos.IEntityMemento)this).Id;

                /// <inheritdoc/>
                global::YAF.Core.Ids.DataSubjectId? {{Interface}}.DataSubject => {{dataSubject}};

                /// <inheritdoc/>
                byte[]? {{Interface}}.GetClear(int field) => field switch
                {
            {{getClear}}            _ => {{OutOfRange}},
                };

                /// <inheritdoc/>
                void {{Interface}}.SetClear(int field, byte[]? value)
                {
                    switch (field)
                    {
            {{setClear}}            default:
                            {{OutOfRange}};
                    }
                }

                /// <inheritdoc/>
                string? {{Interface}}.GetStored(int field) => field switch
                {
            {{getStored}}            _ => {{OutOfRange}},
                };

                /// <inheritdoc/>
                void {{Interface}}.SetStored(int field, string? value)
                {
                    switch (field)
                    {
            {{setStored}}            default:
                            {{OutOfRange}};
                    }
                }

                /// <inheritdoc/>
                string? {{Interface}}.GetHash(int field) => field switch
                {
            {{getHash}}            _ => {{OutOfRange}},
                };

                /// <inheritdoc/>
                void {{Interface}}.SetHash(int field, string? value)
                {
                    switch (field)
                    {
            {{setHash}}            default:
                            {{OutOfRange}};
                    }
                }

                /// <inheritdoc/>
                void {{Interface}}.MarkErased() => {{markErased}};

            """.Replace("\r\n", "\n");
    }

    // The [FieldId] pin, or the declaring interface as written in source and the member.
    private static string FieldId(IPropertySymbol property) =>
        property.GetAttributes().FirstOrDefault(attribute => Name(attribute) == FieldIdPin)?.ConstructorArguments[0].Value as string
        ?? $"{property.ContainingType.ToDisplayString(s_sourceName)}.{property.Name}";

    /// <summary>
    /// Whether the generated code can turn a member of the type into bytes and back: <c>string</c>, <c>byte[]</c>, <c>EmailAddress</c>,
    /// <c>Currency</c>, <c>Percentage</c> and their nullable forms. A nullable reference type is the same symbol; a nullable value type is
    /// none of them. YAF5002 reports a protected member of any other type.
    /// </summary>
    public static bool IsConvertible(ITypeSymbol type) => Converters(type, "value").ToBytes is not null;

    // The expression that gives the member's UTF-8 bytes, and the statement that sets the member from the bytes in value.
    private static (string GetValue, string SetValue) Conversion(ITypeSymbol type, string member, string name)
    {
        var (toBytes, fromBytes) = Converters(type, member);
        if (toBytes is null)
        {
            var unsupported = $"throw new global::System.NotSupportedException(\"{name} has a type that cannot be protected.\")";
            return (unsupported, $"{member} = value is null ? default! : {unsupported}");
        }

        return ($"{member} is null ? null : {toBytes}", $"{member} = value is null ? default! : {fromBytes}");
    }

    // The table of conversions: the expression that gives a non-null member's UTF-8 bytes and the one that makes its value from the bytes
    // in value, or nulls for a type with no conversion.
    private static (string? ToBytes, string? FromBytes) Converters(ITypeSymbol type, string member)
    {
        const string Utf8 = "global::System.Text.Encoding.UTF8";
        const string Text = Utf8 + ".GetString(value)";
        const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
        return type switch
        {
            { SpecialType: SpecialType.System_String } => ($"{Utf8}.GetBytes({member})", Text),
            IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } => (member, "value"),
            _ => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) switch
            {
                EmailAddress => ($"{Utf8}.GetBytes({member}.Value)", $"ProtectedClear.Restore({EmailAddress}.Create({Text}))"),
                Currency => ($"{Utf8}.GetBytes({member}.Code)", $"ProtectedClear.Restore({Currency}.FromCode({Text}))"),
                Percentage => (
                    $"{Utf8}.GetBytes({member}.Value.ToString({Invariant}))",
                    $"ProtectedClear.Restore({Percentage}.Create(decimal.Parse({Text}, global::System.Globalization.NumberStyles.Number, {Invariant})))"),
                _ => ((string?)null, (string?)null),
            },
        };
    }

    // The classifications of the member and of its type, which add up.
    private static List<string?> Classifications(IPropertySymbol property)
    {
        var type = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : property.Type;
        return property.GetAttributes().Concat(type.GetAttributes()).Select(Name).ToList();
    }

    private static string? Name(AttributeData attribute) => attribute.AttributeClass?.ToDisplayString();
}
