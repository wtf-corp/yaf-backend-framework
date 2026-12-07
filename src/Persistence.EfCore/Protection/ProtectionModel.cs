using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Maps the tables of field protection (<c>05</c> §6): <c>yaf_subject_keys</c> for a context that implements
/// <see cref="ISubjectKeysDbContext"/>. The column names are set here, so the table is the same under any naming convention.
/// </summary>
internal static class ProtectionModel
{
    // "yaf1:" (5) + a key id of at most 32 characters + ":" + base64url of a 12-byte nonce, a 32-byte key and a 16-byte tag (80) is 118.
    private const int WrappedKeyMaxLength = 200;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not ISubjectKeysDbContext)
        {
            return;
        }

        modelBuilder.Entity<SubjectKeyRow>(row =>
        {
            row.ToTable("yaf_subject_keys");
            row.HasKey(key => key.Id);
            row.Property(key => key.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(key => key.TenantId).HasColumnName("tenant_id");
            row.Property(key => key.SubjectId).HasColumnName("subject_id");
            row.Property(key => key.WrappedKey).HasColumnName("wrapped_key").HasMaxLength(WrappedKeyMaxLength);
            row.Property(key => key.CreatedAt).HasColumnName("created_at");
            row.Property(key => key.DestroyedAt).HasColumnName("destroyed_at");
            row.HasIndex(key => new { key.TenantId, key.SubjectId })
                .IsUnique()
                .HasFilter("destroyed_at IS NULL")
                .HasDatabaseName("ux_yaf_subject_keys_tenant_subject");
        });
    }
}
