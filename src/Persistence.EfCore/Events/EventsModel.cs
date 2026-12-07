using Microsoft.EntityFrameworkCore;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Maps <c>yaf_business_events</c> for a context that implements <see cref="IBusinessEventsDbContext"/> and <c>yaf_security_events</c> for
/// one that implements <see cref="ISecurityEventsDbContext"/> (<c>05</c> §8). The column names are set here, so the tables are the same under
/// any naming convention. Both are partitioned by month of <c>occurred_at</c>, which PostgreSQL requires in their keys.
/// </summary>
internal static class EventsModel
{
    private const int CodeMaxLength = 100;
    private const int PrincipalMaxLength = 200;
    private const int OriginMaxLength = 50;
    private const int TraceIdMaxLength = 32;
    private const int NameMaxLength = 16;
    private const int ClientAddressMaxLength = 45;
    private const int ResourceMaxLength = 500;
    private const int ReasonMaxLength = 1000;

    // jsonb has no length; every string of the model needs one (05 §2), and 1 MiB of text bounds what one event records.
    private const int DataMaxLength = 1_048_576;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        if (context is IBusinessEventsDbContext)
        {
            modelBuilder.Entity<BusinessEventRow>(row =>
            {
                row.ToTable("yaf_business_events");
                row.HasKey(evt => new { evt.Id, evt.OccurredAt });
                row.Property(evt => evt.Id).HasColumnName("id").ValueGeneratedNever();
                row.Property(evt => evt.TenantId).HasColumnName("tenant_id");
                row.Property(evt => evt.OccurredAt).HasColumnName("occurred_at");
                row.Property(evt => evt.Code).HasColumnName("code").HasMaxLength(CodeMaxLength);
                row.Property(evt => evt.SubjectId).HasColumnName("subject_id");
                row.Property(evt => evt.Data).HasColumnName("data").HasColumnType("jsonb").HasMaxLength(DataMaxLength);
                row.Property(evt => evt.Actor).HasColumnName("actor").HasMaxLength(PrincipalMaxLength);
                row.Property(evt => evt.Initiator).HasColumnName("initiator").HasMaxLength(PrincipalMaxLength);
                row.Property(evt => evt.Origin).HasColumnName("origin").HasMaxLength(OriginMaxLength);
                row.Property(evt => evt.CorrelationId).HasColumnName("correlation_id");
                row.Property(evt => evt.TraceId).HasColumnName("trace_id").HasMaxLength(TraceIdMaxLength);
            });
        }

        if (context is ISecurityEventsDbContext)
        {
            modelBuilder.Entity<SecurityEventRow>(row =>
            {
                row.ToTable("yaf_security_events");
                row.HasKey(evt => new { evt.Id, evt.OccurredAt });
                row.Property(evt => evt.Id).HasColumnName("id").ValueGeneratedNever();
                row.Property(evt => evt.OccurredAt).HasColumnName("occurred_at");
                row.Property(evt => evt.Type).HasColumnName("type").HasMaxLength(CodeMaxLength);
                row.Property(evt => evt.Severity).HasColumnName("severity").HasMaxLength(NameMaxLength);
                row.Property(evt => evt.Tenant).HasColumnName("tenant_id");
                row.Property(evt => evt.Actor).HasColumnName("actor").HasMaxLength(PrincipalMaxLength);
                row.Property(evt => evt.Initiator).HasColumnName("initiator").HasMaxLength(PrincipalMaxLength);
                row.Property(evt => evt.Origin).HasColumnName("origin").HasMaxLength(OriginMaxLength);
                row.Property(evt => evt.ClientAddress).HasColumnName("client_address").HasMaxLength(ClientAddressMaxLength);
                row.Property(evt => evt.CorrelationId).HasColumnName("correlation_id");
                row.Property(evt => evt.TraceId).HasColumnName("trace_id").HasMaxLength(TraceIdMaxLength);
                row.Property(evt => evt.Outcome).HasColumnName("outcome").HasMaxLength(NameMaxLength);
                row.Property(evt => evt.Resource).HasColumnName("resource").HasMaxLength(ResourceMaxLength);
                row.Property(evt => evt.Reason).HasColumnName("reason").HasMaxLength(ReasonMaxLength);
                row.Property(evt => evt.Data).HasColumnName("data").HasColumnType("jsonb").HasMaxLength(DataMaxLength);
            });
        }
    }
}
