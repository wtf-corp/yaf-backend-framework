using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Maps <c>yaf_outbox</c> for a context that implements <see cref="IOutboxDbContext"/>, and <c>yaf_inbox</c> and <c>yaf_inbox_dead</c> for one
/// that implements <see cref="IInboxDbContext"/> (<c>05</c> §2, <c>06</c> §3, §4, §6). The column names are set here, so the tables are the
/// same under any naming convention. The outbox gets the index of the claim and the one on the partition key, both over the open rows only.
/// </summary>
internal static class MessagingModel
{
    // A wire name is <app>.<context>.<name>.v<n>; a consumer name and a relay instance are as short; a partition key is an id as text.
    private const int NameMaxLength = 200;
    private const int ReasonMaxLength = 1000;

    // jsonb and text have no length; every string of the model needs one (05 §2), and 1 MiB bounds an envelope, as it bounds an event's data.
    private const int EnvelopeMaxLength = 1_048_576;

    private const string Unpublished = "published_at IS NULL";

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is IOutboxDbContext)
        {
            modelBuilder.Entity<OutboxRow>(row =>
            {
                row.ToTable("yaf_outbox");
                row.HasKey(outbox => outbox.Id);
                row.Property(outbox => outbox.Id).HasColumnName("id").ValueGeneratedNever();
                row.Property(outbox => outbox.TenantId).HasColumnName("tenant_id");
                row.Property(outbox => outbox.Type).HasColumnName("type").HasMaxLength(NameMaxLength);
                row.Property(outbox => outbox.PartitionKey).HasColumnName("partition_key").HasMaxLength(NameMaxLength);
                row.Property(outbox => outbox.Envelope).HasColumnName("envelope").HasColumnType("jsonb").HasMaxLength(EnvelopeMaxLength);
                row.Property(outbox => outbox.CreatedAt).HasColumnName("created_at");
                row.Property(outbox => outbox.NotBefore).HasColumnName("not_before");
                row.Property(outbox => outbox.Attempts).HasColumnName("attempts");
                row.Property(outbox => outbox.LastError).HasColumnName("last_error").HasMaxLength(ReasonMaxLength);
                row.Property(outbox => outbox.ClaimedBy).HasColumnName("claimed_by").HasMaxLength(NameMaxLength);
                row.Property(outbox => outbox.ClaimedUntil).HasColumnName("claimed_until");
                row.Property(outbox => outbox.PublishedAt).HasColumnName("published_at");
                row.Property(outbox => outbox.ParkedAt).HasColumnName("parked_at");
                row.Property(outbox => outbox.DiscardedAt).HasColumnName("discarded_at");
                row.HasIndex(outbox => new { outbox.PublishedAt, outbox.NotBefore, outbox.Id }, "ix_yaf_outbox_claim").HasFilter(Unpublished);
                row.HasIndex(outbox => outbox.PartitionKey, "ix_yaf_outbox_partition_key").HasFilter(Unpublished);
            });
        }

        if (context is IInboxDbContext)
        {
            modelBuilder.Entity<InboxRow>(row =>
            {
                row.ToTable("yaf_inbox");
                row.HasKey(inbox => new { inbox.Consumer, inbox.MessageId });
                row.Property(inbox => inbox.Consumer).HasColumnName("consumer").HasMaxLength(NameMaxLength);
                row.Property(inbox => inbox.MessageId).HasColumnName("message_id").ValueGeneratedNever();
                row.Property(inbox => inbox.TenantId).HasColumnName("tenant_id");
                row.Property(inbox => inbox.HandledAt).HasColumnName("handled_at");
            });
            modelBuilder.Entity<InboxDeadRow>(row =>
            {
                row.ToTable("yaf_inbox_dead");
                row.HasKey(dead => dead.Id);
                row.Property(dead => dead.Id).HasColumnName("id").ValueGeneratedNever();
                row.Property(dead => dead.TenantId).HasColumnName("tenant_id");
                row.Property(dead => dead.Consumer).HasColumnName("consumer").HasMaxLength(NameMaxLength);
                row.Property(dead => dead.MessageId).HasColumnName("message_id");
                row.Property(dead => dead.Type).HasColumnName("type").HasMaxLength(NameMaxLength);
                row.Property(dead => dead.Reason).HasColumnName("reason").HasMaxLength(ReasonMaxLength);
                row.Property(dead => dead.Envelope).HasColumnName("envelope").HasColumnType("text").HasMaxLength(EnvelopeMaxLength);
                row.Property(dead => dead.DeliveryCount).HasColumnName("delivery_count");
                row.Property(dead => dead.DeadAt).HasColumnName("dead_at");
            });
        }
    }
}
