using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Messaging;

namespace IntegrationTestApp;

// The test app's context, which also keeps its outbox and inbox. Its schema comes only from the migrations in Migrations/, made with
// dotnet ef (05 §9).
internal sealed class TestAppContext(DbContextOptions<TestAppContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), IOutboxDbContext, IInboxDbContext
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
