using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Repositories;

// The repository base on PostgreSQL (05 §3): each test stores its own course in a database of its own and reads it in new scopes.
[Trait("Category", "Docker")]
public sealed class AggregateRepositoryTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();
    private readonly LessonId _lesson = LessonId.New();

    [Fact]
    public async Task FindAsync_Twice_ReturnsTheSameInstance()
    {
        using var scope = new CourseScope(await SeedAsync(), _tenant);

        var first = await scope.Repository.FindAsync(_id, _ct);
        var second = await scope.Repository.FindAsync(_id, _ct);

        first.Should().NotBeNull();
        second.Should().BeSameAs(first);
    }

    [Fact]
    public async Task UpdateAsync_StaleVersion_ThrowsConcurrencyConflict()
    {
        var connectionString = await SeedAsync();
        using var stale = new CourseScope(connectionString, _tenant);
        var course = await FindAsync(stale);
        using (var other = new CourseScope(connectionString, _tenant))
        {
            var current = await FindAsync(other);
            current.Rename("Changed by another scope");
            await other.Repository.UpdateAsync(current, _ct);
            await other.Context.SaveChangesAsync(_ct);
        }

        using var later = new CourseScope(connectionString, _tenant);
        course.Rename("Changed on a stale read");

        var update = () => later.Repository.UpdateAsync(course, _ct).AsTask();

        await update.Should().ThrowAsync<ConcurrencyConflictException>();
    }

    [Fact]
    public async Task UpdateAsync_ExpectedVersionComesFromTheChangeTracker()
    {
        using var scope = new CourseScope(await SeedAsync(), _tenant);
        var course = await FindAsync(scope);
        var data = scope.Context.Courses.Local.Single();
        scope.Context.Entry(data).Property(row => row.Version).OriginalValue = Guid.CreateVersion7();
        course.Rename("Renamed");

        var update = () => scope.Repository.UpdateAsync(course, _ct).AsTask();

        await update.Should().ThrowAsync<ConcurrencyConflictException>();
        data.Version.Should().Be(course.Version.Value);
    }

    [Fact]
    public async Task UpdateAsync_OnlyChildChanged_MarksTheRootModified()
    {
        using var scope = new CourseScope(await SeedAsync(), _tenant);
        var course = await FindAsync(scope);
        course.RenameLesson(_lesson, "Renamed lesson");

        await scope.Repository.UpdateAsync(course, _ct);

        scope.Context.Entry(scope.Context.Courses.Local.Single()).State.Should().Be(EntityState.Modified);
    }

    [Fact]
    public async Task UpdateAsync_OnlyChildAdded_MarksTheRootModified()
    {
        using var scope = new CourseScope(await SeedAsync(), _tenant);
        var course = await FindAsync(scope);
        course.AddLesson(LessonId.New(), "Added lesson");

        await scope.Repository.UpdateAsync(course, _ct);

        scope.Context.Entry(scope.Context.Courses.Local.Single()).State.Should().Be(EntityState.Modified);
    }

    [Fact]
    public async Task RemoveAsync_RemovesTheData()
    {
        var connectionString = await SeedAsync();
        using (var scope = new CourseScope(connectionString, _tenant))
        {
            await scope.Repository.RemoveAsync(await FindAsync(scope), _ct);
            await scope.Context.SaveChangesAsync(_ct);
        }

        using var later = new CourseScope(connectionString, _tenant);

        var found = await later.Repository.FindAsync(_id, _ct);

        found.Should().BeNull();
    }

    [Fact]
    public async Task Find_AfterRemoveInTheSameScope_ReturnsNull()
    {
        using var scope = new CourseScope(await SeedAsync(), _tenant);
        await scope.Repository.RemoveAsync(await FindAsync(scope), _ct);

        var found = await scope.Repository.FindAsync(_id, _ct);

        found.Should().BeNull();
    }

    private Task<string> SeedAsync()
    {
        var course = Course.Create(_id, "Course");
        course.AddLesson(_lesson, "Lesson");
        return CourseScope.SeedAsync(postgres, _tenant, course, _ct);
    }

    private async Task<Course> FindAsync(CourseScope scope) => (await scope.Repository.FindAsync(_id, _ct).ConfigureAwait(true))!;
}
