using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Processes;
using YAF.Persistence.EfCore.Workers;

namespace IntegrationTestApp;

// The test app's context, which also keeps its outbox, inbox, jobs, process state and leases. Its schema comes only from the migrations
// in Migrations/, made with dotnet ef (05 §9).
internal sealed class TestAppContext(DbContextOptions<TestAppContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), IOutboxDbContext, IInboxDbContext, IJobsDbContext, IProcessDbContext, ILeasesDbContext
{
    public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

    public DbSet<InboxRow> Inbox => Set<InboxRow>();

    public DbSet<InboxDeadRow> InboxDead => Set<InboxDeadRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NoteData>();
        modelBuilder.ApplyYafModel(this);
    }
}
