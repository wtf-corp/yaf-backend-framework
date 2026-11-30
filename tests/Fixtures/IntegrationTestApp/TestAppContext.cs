using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;

namespace IntegrationTestApp;

// The test app's context. Its schema comes only from the migration in Migrations/, made with dotnet ef (05 §9).
internal sealed class TestAppContext(DbContextOptions<TestAppContext> options, IYafDbContextServices services) : YafDbContext(options, services)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<NoteData>();
        modelBuilder.ApplyYafModel(this);
    }
}
