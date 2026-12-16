namespace YAF.Persistence.EfCore.Workers;

/// <summary>
/// A row of <c>yaf_leases</c> (<c>07</c> §4): who holds the lock of one name, and until when. Mapped for a context that implements
/// <see cref="ILeasesDbContext"/>.
/// </summary>
/// <remarks>
/// The key is the name, so a name has at most one holder. The holder renews the row before it expires; after the expiry another may take it
/// over. The table holds names and instants and no tenant's data, so it is shared across tenants.
/// </remarks>
[SharedAcrossTenants("A lease belongs to the service, not to a tenant (07 §4; plan 0032): the table holds names and instants, no tenant's data.")]
public sealed class LeaseRow
{
    /// <summary>
    /// Gets or sets the name of the lock, such as a singleton worker's (column <c>name</c>, at most 200 characters). The row does not check the
    /// length: the database refuses a longer name.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets who holds the lease (column <c>holder</c>, at most 200 characters).</summary>
    public string Holder { get; set; } = string.Empty;

    /// <summary>Gets or sets when the lease ends unless it is renewed (column <c>expires_at</c>).</summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Gets or sets when the lease was last renewed, or taken when it never was (column <c>renewed_at</c>).</summary>
    public DateTimeOffset RenewedAt { get; set; }
}
