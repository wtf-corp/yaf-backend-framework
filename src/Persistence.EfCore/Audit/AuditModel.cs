using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Maps the four tables of the audit trail (<c>05</c> §7) for a context that implements <see cref="IAuditDbContext"/>. The column names are
/// set here, so the tables are the same under any naming convention. <c>yaf_audit</c> and <c>yaf_audit_seals</c> are partitioned by month of
/// <c>occurred_at</c>, which PostgreSQL requires in their keys.
/// </summary>
internal static class AuditModel
{
    private const int PrincipalMaxLength = 200;
    private const int OriginMaxLength = 50;
    private const int TraceIdMaxLength = 32;
    private const int EntityMaxLength = 200;
    private const int OperationMaxLength = 16;

    // jsonb has no length; every string of the model needs one (05 §2), and 1 MiB of text bounds what one change records.
    private const int ChangesMaxLength = 1_048_576;

    // SHA-256 and HMAC-SHA-256 as lower-case hexadecimal digits; a key id of a ring is [a-z0-9-]{1,32}.
    private const int HashLength = 64;
    private const int KeyIdMaxLength = 32;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not IAuditDbContext)
        {
            return;
        }

        modelBuilder.Entity<AuditRow>(row =>
        {
            row.ToTable("yaf_audit");
            row.HasKey(audit => new { audit.Id, audit.OccurredAt });
            row.Property(audit => audit.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(audit => audit.TenantId).HasColumnName("tenant_id");
            row.Property(audit => audit.OccurredAt).HasColumnName("occurred_at");
            row.Property(audit => audit.Actor).HasColumnName("actor").HasMaxLength(PrincipalMaxLength);
            row.Property(audit => audit.Initiator).HasColumnName("initiator").HasMaxLength(PrincipalMaxLength);
            row.Property(audit => audit.Origin).HasColumnName("origin").HasMaxLength(OriginMaxLength);
            row.Property(audit => audit.CorrelationId).HasColumnName("correlation_id");
            row.Property(audit => audit.TraceId).HasColumnName("trace_id").HasMaxLength(TraceIdMaxLength);
            row.Property(audit => audit.Entity).HasColumnName("entity").HasMaxLength(EntityMaxLength);
            row.Property(audit => audit.EntityId).HasColumnName("entity_id");
            row.Property(audit => audit.Operation).HasColumnName("operation").HasMaxLength(OperationMaxLength);
            row.Property(audit => audit.Changes).HasColumnName("changes").HasColumnType("jsonb").HasMaxLength(ChangesMaxLength);
            row.Property(audit => audit.XactId).HasColumnName("xact_id");
        });
        modelBuilder.Entity<AuditSealRow>(row =>
        {
            row.ToTable("yaf_audit_seals");
            row.HasKey(seal => new { seal.AuditId, seal.OccurredAt });
            row.Property(seal => seal.AuditId).HasColumnName("audit_id").ValueGeneratedNever();
            row.Property(seal => seal.OccurredAt).HasColumnName("occurred_at");
            row.Property(seal => seal.TenantId).HasColumnName("tenant_id");
            row.Property(seal => seal.Sequence).HasColumnName("sequence");
            row.Property(seal => seal.PrevHash).HasColumnName("prev_hash").HasMaxLength(HashLength);
            row.Property(seal => seal.Hash).HasColumnName("hash").HasMaxLength(HashLength);
        });
        modelBuilder.Entity<AuditCheckpointRow>(row =>
        {
            row.ToTable("yaf_audit_checkpoints");
            row.HasKey(checkpoint => checkpoint.Id);
            row.Property(checkpoint => checkpoint.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(checkpoint => checkpoint.TenantId).HasColumnName("tenant_id");
            row.Property(checkpoint => checkpoint.Month).HasColumnName("month");
            row.Property(checkpoint => checkpoint.LastSequence).HasColumnName("last_sequence");
            row.Property(checkpoint => checkpoint.LastHash).HasColumnName("last_hash").HasMaxLength(HashLength);
            row.Property(checkpoint => checkpoint.RowCount).HasColumnName("row_count");
            row.Property(checkpoint => checkpoint.KeyId).HasColumnName("key_id").HasMaxLength(KeyIdMaxLength);
            row.Property(checkpoint => checkpoint.Signature).HasColumnName("signature").HasMaxLength(HashLength);
            row.Property(checkpoint => checkpoint.CreatedAt).HasColumnName("created_at");
        });
        modelBuilder.Entity<AuditAnchorRow>(row =>
        {
            row.ToTable("yaf_audit_anchor");
            row.HasKey(anchor => anchor.Id);
            row.Property(anchor => anchor.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(anchor => anchor.TenantId).HasColumnName("tenant_id");
            row.Property(anchor => anchor.Sequence).HasColumnName("sequence");
            row.Property(anchor => anchor.Hash).HasColumnName("hash").HasMaxLength(HashLength);
            row.Property(anchor => anchor.AnchoredAt).HasColumnName("anchored_at");
        });
    }
}
