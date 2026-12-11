using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Protection;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

/// <summary>
/// The Registrations service's context. <see cref="InfrastructureModule.AddRegistrationsInfrastructure"/> registers it. It keeps the
/// attendees' data keys in <c>yaf_subject_keys</c> (05 §6) and the audit trail of the attendees in <c>yaf_audit</c>, sealed and verified by
/// YAF (05 §7). The messages its consumers handled are recorded in <c>yaf_inbox</c>, in the transaction of the handler, and
/// <c>yaf_inbox_dead</c> keeps the dead letters of a transport that cannot (06 §4, §6).
/// </summary>
/// <param name="options">The options <c>AddYafPostgres</c> registers.</param>
/// <param name="services">What YAF's interceptors need.</param>
public sealed class RegistrationsDbContext(DbContextOptions<RegistrationsDbContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), ISubjectKeysDbContext, IAuditDbContext, IInboxDbContext
{
    /// <summary>Gets the stored attendees.</summary>
    internal DbSet<AttendeeData> Attendees => Set<AttendeeData>();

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
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RegistrationsDbContext).Assembly);
        modelBuilder.ApplyYafModel(this);
    }
}
