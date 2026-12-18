using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Processes;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Workers;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

/// <summary>
/// The Registrations service's context. <see cref="InfrastructureModule.AddRegistrationsInfrastructure"/> registers it. It keeps the
/// attendees' data keys in <c>yaf_subject_keys</c> (05 §6) and the audit trail of the attendees in <c>yaf_audit</c>, sealed and verified by
/// YAF (05 §7). The messages its consumers handled are recorded in <c>yaf_inbox</c>, in the transaction of the handler, and
/// <c>yaf_inbox_dead</c> keeps the dead letters of a transport that cannot (06 §4, §6). The integration events it publishes are written to
/// <c>yaf_outbox</c> in the transaction of the unit of work that publishes them (06 §3). Its jobs and cron occurrences are in <c>yaf_jobs</c>
/// and <c>yaf_cron_occurrences</c> (07 §1, §3), the state of its process managers in <c>yaf_process_state</c> (04 §9), the leases of its
/// singleton workers in <c>yaf_leases</c> (07 §4), and the business events it records in <c>yaf_business_events</c> (05 §8).
/// </summary>
/// <param name="options">The options <c>AddYafPostgres</c> registers.</param>
/// <param name="services">What YAF's interceptors need.</param>
public sealed class RegistrationsDbContext(DbContextOptions<RegistrationsDbContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), ISubjectKeysDbContext, IAuditDbContext, IInboxDbContext, IOutboxDbContext, IJobsDbContext,
    IProcessDbContext, ILeasesDbContext, IBusinessEventsDbContext
{
    /// <summary>Gets the stored attendees.</summary>
    internal DbSet<AttendeeData> Attendees => Set<AttendeeData>();

    /// <summary>Gets the stored registrations.</summary>
    internal DbSet<RegistrationData> Registrations => Set<RegistrationData>();

    /// <summary>Gets the summaries of the sessions Catalog published.</summary>
    internal DbSet<SessionSummaryData> SessionSummaries => Set<SessionSummaryData>();

    /// <inheritdoc />
    public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

    /// <inheritdoc />
    public DbSet<AuditRow> AuditRows => Set<AuditRow>();

    /// <inheritdoc />
    public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

    /// <inheritdoc />
    public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

    /// <inheritdoc />
    public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

    /// <inheritdoc />
    public DbSet<InboxRow> Inbox => Set<InboxRow>();

    /// <inheritdoc />
    public DbSet<InboxDeadRow> InboxDead => Set<InboxDeadRow>();

    /// <inheritdoc />
    public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

    /// <inheritdoc />
    public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RegistrationsDbContext).Assembly);
        modelBuilder.ApplyYafModel(this);
    }
}
