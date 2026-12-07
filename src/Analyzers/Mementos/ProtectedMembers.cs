using Microsoft.CodeAnalysis;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Decides which memento members are stored protected (05 §6, 02 §11): a member classified <c>[SecretData]</c>,
/// <c>[SensitivePersonalData]</c> or <c>[PersonalData]</c>, on itself or on its type, unless it is only <c>[PersonalData]</c> and marked
/// <c>[StoredInClear]</c>. The classifications of the member and of its type add up, as in redaction.
/// </summary>
internal static class ProtectedMembers
{
    private const string Secret = "YAF.Core.Classification.SecretDataAttribute";

    private const string SensitivePersonal = "YAF.Core.Classification.SensitivePersonalDataAttribute";

    private const string Personal = "YAF.Core.Classification.PersonalDataAttribute";

    private const string StoredInClear = "YAF.Core.Classification.StoredInClearAttribute";

    private const string Searchable = "YAF.Core.Classification.SearchableAttribute";

    private const string DataSubjectOwned = "YAF.Domain.Mementos.IDataSubjectOwnedMemento";

    /// <summary>Whether the member is stored as ciphertext instead of a plain column.</summary>
    public static bool IsProtected(IPropertySymbol property)
    {
        var type = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : property.Type;
        var classifications = property.GetAttributes().Concat(type.GetAttributes()).Select(Name).ToList();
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

    private static string? Name(AttributeData attribute) => attribute.AttributeClass?.ToDisplayString();
}
