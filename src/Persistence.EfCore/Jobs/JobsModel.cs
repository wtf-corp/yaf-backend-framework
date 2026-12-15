using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Maps <c>yaf_jobs</c> and <c>yaf_cron_occurrences</c> for a context that implements <see cref="IJobsDbContext"/> (<c>05</c> §2, <c>07</c>
/// §1, §3). The column names are set here, so the tables are the same under any naming convention. <c>yaf_jobs</c> gets the two indexes of
/// the claim and the unique one of the deduplication key, each partial; the provider makes the last one treat nulls as equal.
/// </summary>
internal static class JobsModel
{
    // A job name is at most 189 characters and a cron job name 188 (plan 0032); queues, holders, initiators and keys are as short.
    private const int NameMaxLength = 200;
    private const int StatusMaxLength = 16;
    private const int ReasonMaxLength = 1000;

    // A W3C traceparent of version 00 is 55 characters.
    private const int TraceParentMaxLength = 55;

    // jsonb has no length; every string of the model needs one (05 §2), and 1 MiB bounds a payload, as it bounds an envelope.
    private const int PayloadMaxLength = 1_048_576;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is not IJobsDbContext)
        {
            return;
        }

        modelBuilder.Entity<JobRow>(row =>
        {
            row.ToTable("yaf_jobs");
            row.HasKey(job => job.Id);
            row.Property(job => job.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(job => job.Tenant).HasColumnName("tenant_id");
            row.Property(job => job.Name).HasColumnName("name").HasMaxLength(NameMaxLength);
            row.Property(job => job.Queue).HasColumnName("queue").HasMaxLength(NameMaxLength);
            row.Property(job => job.Payload).HasColumnName("payload").HasColumnType("jsonb").HasMaxLength(PayloadMaxLength);
            row.Property(job => job.Initiator).HasColumnName("initiator").HasMaxLength(NameMaxLength);
            row.Property(job => job.CorrelationId).HasColumnName("correlation_id");
            row.Property(job => job.TraceParent).HasColumnName("trace_parent").HasMaxLength(TraceParentMaxLength);
            row.Property(job => job.NotBefore).HasColumnName("not_before");
            row.Property(job => job.Attempts).HasColumnName("attempts");
            row.Property(job => job.MaxAttempts).HasColumnName("max_attempts");
            row.Property(job => job.ClaimNumber).HasColumnName("claim_no");
            row.Property(job => job.Timeout).HasColumnName("timeout");
            row.Property(job => job.ClaimedBy).HasColumnName("claimed_by").HasMaxLength(NameMaxLength);
            row.Property(job => job.ClaimedUntil).HasColumnName("claimed_until");
            row.Property(job => job.LastError).HasColumnName("last_error").HasMaxLength(ReasonMaxLength);
            row.Property(job => job.DeduplicationKey).HasColumnName("dedup_key").HasMaxLength(NameMaxLength);
            row.Property(job => job.CreatedAt).HasColumnName("created_at");
            row.Property(job => job.CompletedAt).HasColumnName("completed_at");
            row.Property(job => job.Status).HasColumnName("status").HasMaxLength(StatusMaxLength);
            row.HasIndex(job => new { job.Queue, job.NotBefore, job.Id }, "ix_yaf_jobs_claim").HasFilter("status = 'pending'");
            row.HasIndex(job => new { job.Queue, job.ClaimedUntil }, "ix_yaf_jobs_expired_claim").HasFilter("status = 'running'");
            row.HasIndex(job => new { job.Tenant, job.Name, job.DeduplicationKey }, "ix_yaf_jobs_dedup").IsUnique()
                .HasFilter("status IN ('pending', 'running') AND dedup_key IS NOT NULL");
        });
        modelBuilder.Entity<CronOccurrenceRow>(row =>
        {
            row.ToTable("yaf_cron_occurrences");
            row.HasKey(occurrence => new { occurrence.JobName, occurrence.ScheduledFor });
            row.Property(occurrence => occurrence.JobName).HasColumnName("job_name").HasMaxLength(NameMaxLength);
            row.Property(occurrence => occurrence.ScheduledFor).HasColumnName("scheduled_for");
            row.Property(occurrence => occurrence.Status).HasColumnName("status").HasMaxLength(StatusMaxLength);
            row.Property(occurrence => occurrence.JobId).HasColumnName("job_id");
            row.Property(occurrence => occurrence.CreatedAt).HasColumnName("created_at");
        });
    }
}
