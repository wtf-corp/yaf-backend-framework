using Microsoft.EntityFrameworkCore;
using ParityApp.Items;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Idempotency;

namespace ParityApp;

// The parity application's context: its items and the idempotency keys. Its schema comes only from the migrations in Migrations/ (05 §9).
public sealed class ParityContext(DbContextOptions<ParityContext> options, IYafDbContextServices services)
    : YafDbContext(options, services), IIdempotencyDbContext
{
    public DbSet<IdempotencyRow> IdempotencyKeys => Set<IdempotencyRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<ItemData>(item =>
        {
            item.Property(data => data.Id).ValueGeneratedNever();
            item.Property(data => data.Name).HasMaxLength(200);
            item.Property(data => data.Description).HasMaxLength(2000);
        });
        modelBuilder.ApplyYafModel(this);
    }
}
