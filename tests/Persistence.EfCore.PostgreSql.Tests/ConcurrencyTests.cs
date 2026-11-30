using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;
using ChangeCourse = Persistence.EfCore.PostgreSql.Tests.Pipeline.ChangeCourseHandler.Command;

namespace Persistence.EfCore.PostgreSql.Tests;

// Exit 2 of M3 (18 §2; 04 §11, 05 §11 concurrency): two commands load the same course, the other one commits first, and the second
// cannot commit, through the pipeline on PostgreSQL. Each test stores its own course with two lessons in a database of its own.
[Trait("Category", "Docker")]
public sealed class ConcurrencyTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();
    private readonly LessonId _first = LessonId.New();
    private readonly LessonId _second = LessonId.New();

    [Fact]
    public async Task TwoCommandsChangingDifferentChildren_SecondConflicts()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());

        var result = await host.SendAsync(
            AfterAnotherCommits(host, course => course.RenameLesson(_first, "Renamed first"), course => course.RenameLesson(_second, "Renamed second")),
            _ct);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        (await host.StoredAsync(_id, _ct))!.LessonRows.Select(lesson => lesson.Topic).Should().BeEquivalentTo("Renamed first", "Second");
    }

    [Fact]
    public async Task TwoCommandsEachAddingAChild_SecondConflicts()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());

        var result = await host.SendAsync(
            AfterAnotherCommits(host, course => course.AddLesson(LessonId.New(), "Added first"), course => course.AddLesson(LessonId.New(), "Added second")),
            _ct);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        (await host.StoredAsync(_id, _ct))!.LessonRows.Select(lesson => lesson.Topic).Should().BeEquivalentTo("First", "Second", "Added first");
    }

    [Fact]
    public async Task StaleVersion_Conflicts()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());

        var result = await host.SendAsync(AfterAnotherCommits(host, course => course.Rename("Renamed first"), course => course.Rename("Renamed second")), _ct);

        result.ShouldFailWith(ApplicationErrors.ConcurrencyConflict);
        (await host.StoredAsync(_id, _ct))!.Title.Should().Be("Renamed first");
    }

    // A command that loads the course, waits while another command makes the first change in a scope of its own and commits, then makes
    // the second change on the course it loaded before.
    private ChangeCourse AfterAnotherCommits(UnitOfWorkHost host, Action<Course> first, Action<Course> second) =>
        new(_id, async (course, ct) =>
        {
            (await host.SendAsync(ChangeCourse.Applying(_id, first), ct).ConfigureAwait(true)).ShouldSucceed();
            second(course);
            return Result.Success();
        });

    private Task<string> SeedAsync()
    {
        var course = Course.Create(_id, "Course");
        course.AddLesson(_first, "First");
        course.AddLesson(_second, "Second");
        return UnitOfWorkHost.SeedAsync(postgres, _tenant, course, _ct);
    }
}
