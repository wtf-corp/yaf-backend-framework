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
}
