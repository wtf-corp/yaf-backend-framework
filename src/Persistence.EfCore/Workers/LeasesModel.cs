using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Workers;

/// <summary>
/// Maps <c>yaf_leases</c> for a context that implements <see cref="ILeasesDbContext"/> (<c>05</c> §2, <c>07</c> §4). The column names are set
/// here, so the table is the same under any naming convention.
/// </summary>
internal static class LeasesModel
{
    // The bound of the names and claim holders of the other framework tables (plan 0032).
    private const int NameMaxLength = 200;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not ILeasesDbContext)
        {
            return;
        }

        modelBuilder.Entity<LeaseRow>(row =>
        {
            row.ToTable("yaf_leases");
            row.HasKey(lease => lease.Name);
            row.Property(lease => lease.Name).HasColumnName("name").HasMaxLength(NameMaxLength);
            row.Property(lease => lease.Holder).HasColumnName("holder").HasMaxLength(NameMaxLength);
            row.Property(lease => lease.ExpiresAt).HasColumnName("expires_at");
            row.Property(lease => lease.RenewedAt).HasColumnName("renewed_at");
        });
    }
}
