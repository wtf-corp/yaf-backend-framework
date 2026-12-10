using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Protection;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Infrastructure.Persistence;

/// <summary>
/// The Catalog service's context. <see cref="InfrastructureModule.AddCatalogInfrastructure"/> registers it; its schema comes only from the
/// migrations in <c>Persistence/Migrations/</c> (05 §9). It keeps the speakers' data keys in <c>yaf_subject_keys</c> (05 §6) and the audit
/// trail of the sessions and their speakers in <c>yaf_audit</c>, sealed and verified by YAF (05 §7), and the business events it records,
/// such as <c>session.published</c>, in <c>yaf_business_events</c>, and its security events, such as <c>authz.denied</c>, in
/// <c>yaf_security_events</c> (05 §8; 09 §8). The integration events it publishes are written to <c>yaf_outbox</c> in the transaction of
/// the unit of work that publishes them (06 §3).
/// </summary>
/// <param name="options">The options <c>AddYafPostgres</c> registers.</param>
/// <param name="services">What YAF's interceptors need.</param>
#region context
public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), ISubjectKeysDbContext, IAuditDbContext, IBusinessEventsDbContext, ISecurityEventsDbContext,
    IOutboxDbContext
{
    /// <summary>Gets the stored sessions.</summary>
    internal DbSet<SessionData> Sessions => Set<SessionData>();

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
    public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();

    /// <inheritdoc />
    public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();

    /// <inheritdoc />
    public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
        modelBuilder.ApplyYafModel(this);
    }
}
#endregion
