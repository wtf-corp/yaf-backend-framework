namespace YAF.Persistence.EfCore;

/// <summary>
/// Marks a data class whose table has no tenant: reference data that every tenant reads (05 §4). Every other entity type of a YAF context is
/// tenant-owned or a child of a tenant-owned one, or the model fails to build.
/// </summary>
/// <remarks>
/// The rows of a marked table are visible to every tenant: no tenant filter and no row-level security apply to them. The reason is kept for
/// review; YAF's architecture rules list every marked class with it.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [SharedAcrossTenants("The list of countries is the same for every tenant.")]
/// internal sealed class CountryData
/// {
///     public string Code { get; set; } = string.Empty;
/// }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class SharedAcrossTenantsAttribute : Attribute
{
    /// <summary>Initializes a new instance with the reason the table has no tenant.</summary>
    /// <param name="reason">Why the rows belong to no tenant.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is empty or white space.</exception>
    public SharedAcrossTenantsAttribute(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Reason = reason;
    }

    /// <summary>Gets why the rows belong to no tenant.</summary>
    public string Reason { get; }

    /// <summary>
    /// Gets a value indicating whether the class may hold protected fields, such as the credentials of a service whose exchange rates every
    /// tenant reads. <see langword="false"/> by default: the startup check <c>protected-data</c> then refuses a marked class with protected
    /// fields, because the associated data of a protected value holds the row's tenant (<c>05</c> §6).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Set it to <see langword="true"/> only when the class holds key-ring fields alone: <c>[SecretData]</c> members, and the personal members of a
    /// memento marked <c>[NoDataSubject]</c>. A field protected with a data subject's key (a memento that is an
    /// <c>IDataSubjectOwnedMemento</c>) still fails the start, since that key belongs to a tenant. The declaration is a design choice made per
    /// class, not an unsafe option: it is allowed in every environment and the review list of the architecture rules shows it after the reason.
    /// </para>
    /// <para>
    /// Key: the values are sealed under the current key of the <c>encryption</c> ring with the empty tenant id (16 zero bytes) in place of the
    /// tenant id of the associated data, so a value copied into a tenant's row does not open; they rotate with the ring through re-encryption.
    /// Erasure: the class has no data subject, so no subject erasure reaches it and nothing is crypto-shredded; its personal data is erased by
    /// overwrite through its eraser. Retention: its rows are purged by their <c>[Retention]</c>, like any personal data with no data subject.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// [SharedAcrossTenants("Exchange rates are cached from the rate service for every tenant.", ProtectedData = true)]
    /// [MementoData]
    /// internal sealed partial class RateSourceData : IRateSourceMemento;
    /// </code>
    /// </example>
    public bool ProtectedData { get; init; }
}
