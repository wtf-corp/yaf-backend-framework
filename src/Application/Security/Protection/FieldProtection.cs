namespace YAF.Application.Security.Protection;

/// <summary>Which key encrypts a protected field at rest (<c>05</c> §6).</summary>
public enum FieldProtection
{
    /// <summary>
    /// The current key of the <see cref="KeyPurposes.Encryption"/> ring: every <c>[SecretData]</c> member, and the personal members of a
    /// memento marked <c>[NoDataSubject]</c>.
    /// </summary>
    KeyRing,

    /// <summary>
    /// The data key of the row's data subject, wrapped by the key ring: the personal and sensitive members of an
    /// <c>IDataSubjectOwnedMemento</c>. Destroying that key erases the value (crypto-shredding).
    /// </summary>
    SubjectKey,
}
