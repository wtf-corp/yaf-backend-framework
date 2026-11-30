using Microsoft.EntityFrameworkCore;
using YAF.Persistence.EfCore;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The context of the test model. Its schema comes only from the migrations in Migrations/, made with dotnet ef (05 §9).
internal sealed class CourseContext(DbContextOptions<CourseContext> options, IYafDbContextServices services) : YafDbContext(options, services)
{
    public DbSet<CourseData> Courses => Set<CourseData>();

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
        modelBuilder.ApplyYafModel(this);
    }
}
