using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Processes;

/// <summary>
/// Maps <c>yaf_process_state</c> for a context that implements <see cref="IProcessDbContext"/> (<c>05</c> §2, <c>04</c> §9). The column names
/// are set here, so the table is the same under any naming convention.
/// </summary>
internal static class ProcessModel
{
    // A process type is a consumer name, at most 184 characters (plan 0032); a correlation key is an id as text, bounded like a partition key.
    private const int NameMaxLength = 200;
    private const int StatusMaxLength = 16;

    // jsonb has no length; every string of the model needs one (05 §2), and 1 MiB bounds the state, as it bounds a job's payload.
    private const int DataMaxLength = 1_048_576;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not IProcessDbContext)
        {
            return;
        }

        modelBuilder.Entity<ProcessStateRow>(row =>
        {
            row.ToTable("yaf_process_state");
            row.HasKey(process => process.Id);
            row.Property(process => process.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(process => process.TenantId).HasColumnName("tenant_id");
            row.Property(process => process.ProcessType).HasColumnName("process_type").HasMaxLength(NameMaxLength);
            row.Property(process => process.CorrelationKey).HasColumnName("correlation_key").HasMaxLength(NameMaxLength);
            row.Property(process => process.Data).HasColumnName("data").HasColumnType("jsonb").HasMaxLength(DataMaxLength);
            row.Property(process => process.Status).HasColumnName("status").HasMaxLength(StatusMaxLength);
            row.Property(process => process.Version).HasColumnName("version");
            row.Property(process => process.CreatedAt).HasColumnName("created_at");
            row.Property(process => process.UpdatedAt).HasColumnName("updated_at");
            row.HasIndex(process => new { process.TenantId, process.ProcessType, process.CorrelationKey }, "ix_yaf_process_state_key").IsUnique();
        });
    }
}
