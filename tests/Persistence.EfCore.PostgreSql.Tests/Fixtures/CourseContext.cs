using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Processes;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Workers;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The context of the test model. Its schema comes only from the migrations in Migrations/, made with dotnet ef (05 §9).
internal sealed class CourseContext(DbContextOptions<CourseContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), ISubjectKeysDbContext, IAuditDbContext, IBusinessEventsDbContext, ISecurityEventsDbContext,
        IOutboxDbContext, IInboxDbContext, IJobsDbContext, IProcessDbContext, ILeasesDbContext, IIdempotencyDbContext
{
    public DbSet<CourseData> Courses => Set<CourseData>();

    public DbSet<LearnerData> Learners => Set<LearnerData>();

    public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

    public DbSet<AuditRow> AuditRows => Set<AuditRow>();

    public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

    public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

    public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

    public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();

    public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();

    public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

    public DbSet<InboxRow> Inbox => Set<InboxRow>();

    public DbSet<InboxDeadRow> InboxDead => Set<InboxDeadRow>();

    public DbSet<IdempotencyRow> IdempotencyKeys => Set<IdempotencyRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CourseData>(course =>
        {
            course.Property(data => data.Id).ValueGeneratedNever();
            course.Property(data => data.Title).HasMaxLength(200);
            course.HasMany(data => data.LessonRows).WithOne().HasForeignKey("CourseId").IsRequired();
        });
        modelBuilder.Entity<LessonData>(lesson =>
        {
            lesson.ToTable("lessons");
            lesson.Property(data => data.Id).ValueGeneratedNever();
            lesson.Property(data => data.Topic).HasMaxLength(200);
        });
        modelBuilder.Entity<LearnerData>(learner =>
        {
            learner.Property(data => data.Id).ValueGeneratedNever();
            learner.Property(data => data.FamilyName).HasMaxLength(100);

            // The clear lengths of the two text members; field protection replaces them with the lengths of their ciphertexts (05 §6).
            learner.Property(data => data.AccommodationProtected).HasMaxLength(500);
            learner.Property(data => data.RecoveryCodeProtected).HasMaxLength(64);
        });
        modelBuilder.ApplyYafModel(this);
    }
}
