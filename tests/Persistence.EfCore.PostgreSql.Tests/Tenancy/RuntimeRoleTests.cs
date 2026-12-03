using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Repositories;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// The fixtures of this project migrate as the migrator login and run as the runtime login, as a service does (05 §4 item 3; 15 §3.2), so
// that row-level security can bind the tests. Until the migrator grants (plan 0018, T34), the fixtures grant the runtime role the tables.
[Trait("Category", "Docker")]
public sealed class RuntimeRoleTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Fixture_ConnectsAsARoleWithoutBypass()
    {
        using var scope = new CourseScope(await CourseScope.SeedAsync(postgres, _tenant, Course.Create(CourseId.New(), "Course"), _ct), _tenant);

        var user = await scope.Context.Database.SqlQuery<string>($"SELECT current_user::text AS \"Value\"").SingleAsync(_ct);
        var privileged = await scope.Context.Database
            .SqlQuery<bool>($"SELECT rolsuper OR rolbypassrls AS \"Value\" FROM pg_roles WHERE rolname = current_user")
            .SingleAsync(_ct);

        user.Should().EndWith("_runtime");
        privileged.Should().BeFalse();
    }

    [Fact]
    public async Task RuntimeRole_MayReadAndWriteTheTablesAfterTheFixturesGrant()
    {
        var id = CourseId.New();
        var course = Course.Create(id, "Course");
        course.AddLesson(LessonId.New(), "Lesson");
        var database = await RuntimeGrants.CreateDatabaseAsync(postgres, $"runtime_role_{Guid.CreateVersion7():N}", _ct);
        using (var writer = new CourseScope(database.RuntimeConnectionString, _tenant))
        {
            await writer.Repository.AddAsync(course, _ct);
            await writer.Context.SaveChangesAsync(_ct);
        }

        using (var editor = new CourseScope(database.RuntimeConnectionString, _tenant))
        {
            var stored = (await editor.Repository.FindAsync(id, _ct))!;
            stored.Rename("Renamed");
            await editor.Repository.UpdateAsync(stored, _ct);
            await editor.Context.SaveChangesAsync(_ct);
        }

        using var reader = new CourseScope(database.RuntimeConnectionString, _tenant);
        var title = await reader.Context.Courses.AsNoTracking().Select(data => data.Title).SingleAsync(_ct);
        await reader.Repository.RemoveAsync((await reader.Repository.FindAsync(id, _ct))!, _ct);
        await reader.Context.SaveChangesAsync(_ct);
        var left = await reader.Context.Courses.CountAsync(_ct);

        title.Should().Be("Renamed");
        left.Should().Be(0);
    }
}
