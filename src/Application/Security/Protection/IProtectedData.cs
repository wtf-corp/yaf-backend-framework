using YAF.Core.Ids;

namespace YAF.Application.Security.Protection;

/// <summary>
/// A data object with protected fields, as the <see cref="IFieldProtector"/> reads and writes it (<c>05</c> §6). The data class generated for
/// a memento with a protected member implements it: for a member <c>Email</c> the stored text is <c>EmailProtected</c>, the hash
/// <c>EmailHash</c> and the clear value <c>Email</c>, which is not mapped. Applications do not implement it.
/// </summary>
/// <remarks>
/// A field is addressed by its position in <see cref="ProtectedFields"/>; each accessor throws <see cref="ArgumentOutOfRangeException"/> for a
/// position outside it. The generated code converts clear values to UTF-8 bytes and back.
/// </remarks>
public interface IProtectedData
{
    /// <summary>Gets the protected fields of the object, in a fixed order.</summary>
    IReadOnlyList<ProtectedField> ProtectedFields { get; }

    /// <summary>Gets the id of the row, part of the associated data of each value.</summary>
    Guid RowId { get; }

    /// <summary>
    /// Gets the data subject whose key protects the <see cref="FieldProtection.SubjectKey"/> fields, or <see langword="null"/> when the object
    /// has none.
    /// </summary>
    DataSubjectId? DataSubject { get; }

    /// <summary>Gets the clear bytes of a field.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <returns>The clear bytes, or <see langword="null"/> when the value is <see langword="null"/>.</returns>
    byte[]? GetClear(int field);

    /// <summary>Sets the clear value of a field from its bytes.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <param name="value">The clear bytes, or <see langword="null"/> for the member's default.</param>
    void SetClear(int field, byte[]? value);

    /// <summary>Gets the stored text of a field.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <returns>The stored text, such as <c>yaf1:&lt;key-id&gt;:&lt;data&gt;</c>, or <see langword="null"/>.</returns>
    string? GetStored(int field);

    /// <summary>Sets the stored text of a field.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <param name="value">The stored text, or <see langword="null"/>.</param>
    void SetStored(int field, string? value);

    /// <summary>Gets the lookup hash of a field.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <returns>The hash, <c>&lt;key id&gt;:&lt;hash&gt;</c>, or <see langword="null"/>; always <see langword="null"/> for a field that is not
    /// <see cref="ProtectedField.Searchable"/>.</returns>
    string? GetHash(int field);

    /// <summary>Sets the lookup hash of a field. The protector sets one only for a <see cref="ProtectedField.Searchable"/> field.</summary>
    /// <param name="field">The field's position in <see cref="ProtectedFields"/>.</param>
    /// <param name="value">The hash, or <see langword="null"/>.</param>
    void SetHash(int field, string? value);

    /// <summary>
    /// Marks the object as erased: a value of it could not be read because its data subject's key was destroyed. The aggregate restored from
    /// it then reports <c>IsErased</c>.
    /// </summary>
    void MarkErased();
}
