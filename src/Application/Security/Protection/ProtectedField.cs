namespace YAF.Application.Security.Protection;

/// <summary>
/// One protected member of a data class, as its <see cref="IProtectedData.ProtectedFields"/> lists it (<c>05</c> §6). Generated code creates
/// these; an app does not.
/// </summary>
/// <param name="FieldId">The logical field id, part of the associated data of every value of the field: the <c>[FieldId]</c> pin, or
/// <c>&lt;memento type&gt;.&lt;member&gt;</c> such as <c>Speaker.IMemento.Email</c>. Changing it makes the stored values unreadable.</param>
/// <param name="Protection">Which key encrypts the field.</param>
/// <param name="Searchable">Whether the field has a lookup hash for equality searches (<c>[Searchable]</c>).</param>
/// <exception cref="ArgumentException"><paramref name="FieldId"/> is empty or white space.</exception>
/// <exception cref="ArgumentNullException"><paramref name="FieldId"/> is <see langword="null"/>.</exception>
/// <exception cref="ArgumentOutOfRangeException"><paramref name="Protection"/> is not a member of <see cref="FieldProtection"/>.</exception>
public sealed record ProtectedField(string FieldId, FieldProtection Protection, bool Searchable)
{
    /// <summary>Gets the logical field id, part of the associated data of every value of the field.</summary>
    public string FieldId { get; } = NotBlank(FieldId);

    /// <summary>Gets which key encrypts the field.</summary>
    public FieldProtection Protection { get; } = Enum.IsDefined(Protection)
        ? Protection
        : throw new ArgumentOutOfRangeException(nameof(Protection), Protection, "The value is not a member of FieldProtection.");

    private static string NotBlank(string fieldId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fieldId, nameof(FieldId));
        return fieldId;
    }
}
