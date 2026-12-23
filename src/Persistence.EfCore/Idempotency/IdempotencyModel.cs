using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace YAF.Persistence.EfCore.Idempotency;

/// <summary>
/// Maps <c>yaf_idempotency</c> for a context that implements <see cref="IIdempotencyDbContext"/> (<c>05</c> §2, plan 0038 "Schema and
/// migration plan"). The column names are set here, so the table is the same under any naming convention.
/// </summary>
internal static class IdempotencyModel
{
    private const int KeyMaxLength = 128;
    private const int RequestNameMaxLength = 200;
    private const int ClassificationMaxLength = 40;
    private const int ProtectedKeyIdMaxLength = 100;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not IIdempotencyDbContext)
        {
            return;
        }

        // The row shows its bytes as read-only memory; the column is bytea.
        var bytes = new ValueConverter<ReadOnlyMemory<byte>, byte[]>(memory => memory.ToArray(), array => array);
        modelBuilder.Entity<IdempotencyRow>(row =>
        {
            row.ToTable("yaf_idempotency");
            row.HasKey(idempotency => new { idempotency.TenantId, idempotency.Key });
            row.Property(idempotency => idempotency.TenantId).HasColumnName("tenant_id");
            row.Property(idempotency => idempotency.Key).HasColumnName("key").HasMaxLength(KeyMaxLength);
            row.Property(idempotency => idempotency.RequestName).HasColumnName("request_name").HasMaxLength(RequestNameMaxLength);
            row.Property(idempotency => idempotency.PayloadHash).HasColumnName("payload_hash").HasConversion(bytes);
            row.Property(idempotency => idempotency.Result).HasColumnName("result").HasConversion(bytes);
            row.Property(idempotency => idempotency.Classification).HasColumnName("classification").HasMaxLength(ClassificationMaxLength);
            row.Property(idempotency => idempotency.ProtectedKeyId).HasColumnName("protected_key_id").HasMaxLength(ProtectedKeyIdMaxLength);
            row.Property(idempotency => idempotency.CreatedAt).HasColumnName("created_at");
            row.Property(idempotency => idempotency.ExpiresAt).HasColumnName("expires_at");
            row.HasIndex(idempotency => idempotency.ExpiresAt, "ix_yaf_idempotency_expires_at");
        });
    }
}
