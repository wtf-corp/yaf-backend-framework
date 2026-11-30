using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;
using ChangeCourse = Persistence.EfCore.PostgreSql.Tests.Pipeline.ChangeCourseHandler.Command;

namespace Persistence.EfCore.PostgreSql.Tests;

// The rules of the unit of work (04 §11, 05 §11), proved with commands sent through the pipeline on PostgreSQL. Each test stores its own
// course with one lesson in a database of its own; the course's domain event handler does what the test gives it.
[Trait("Category", "Docker")]
public sealed class UnitOfWorkTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();
    private readonly LessonId _lesson = LessonId.New();

    [Fact]
    public async Task EventHandlerQuery_SeesTheChange()
    {
        IQueryTransaction? queries = null;
        List<string> seen = [];
        var reaction = new CourseChangedHandler.Reaction(async (_, _, context, ct) =>
        {
            seen.Add((await queries!.ExecuteAsync(async token => Result.Success(await TopicAsync(context, token).ConfigureAwait(true)), ct)
                .ConfigureAwait(true)).Value);
            return Result.Success();
        });
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);
        using var scope = host.CreateScope();
        queries = scope.ServiceProvider.GetRequiredService<IQueryTransaction>();

        var result = await UnitOfWorkHost.SendAsync(scope, ChangeCourse.Applying(_id, course => course.RenameLesson(_lesson, "Renamed")), _ct);

        result.ShouldSucceed();
        seen.Should().Equal("Renamed");
    }

    [Fact]
    public async Task FailedResult_RollsEverythingBack()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());

        var result = await host.SendAsync(
            new ChangeCourse(_id, (course, _) =>
            {
                ChangeEverything(course);
                return ValueTask.FromResult(Result.Failure(CourseErrors.Refused.ToError()));
            }),
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        await ShouldBeUnchangedAsync(host);
    }

    [Fact]
    public async Task FailedEventHandler_RollsEverythingBack()
    {
        var reaction = new CourseChangedHandler.Reaction((_, _, _, _) => ValueTask.FromResult(Result.Failure(CourseErrors.Refused.ToError())));
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);

        var result = await host.SendAsync(ChangeCourse.Applying(_id, ChangeEverything), _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        reaction.Calls.Should().Be(1);
        await ShouldBeUnchangedAsync(host);
    }

    [Fact]
    public async Task FlushedTwice_HasOneNewVersion()
    {
        List<Guid> afterFirstFlush = [];
        var reaction = new CourseChangedHandler.Reaction(async (call, courses, context, ct) =>
        {
            afterFirstFlush.Add(await context.Courses.AsNoTracking().Select(data => data.Version).SingleAsync(ct).ConfigureAwait(true));
            return call == 1 ? await RenameAsync(courses, "Renamed by the handler", ct).ConfigureAwait(true) : Result.Success();
        });
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);
        var seeded = (await host.StoredAsync(_id, _ct))!.Version;

        var result = await host.SendAsync(ChangeCourse.Applying(_id, course => course.Rename("Renamed")), _ct);

        result.ShouldSucceed();
        var stored = (await host.StoredAsync(_id, _ct))!;
        stored.Title.Should().Be("Renamed by the handler");
        stored.Version.Should().NotBe(seeded);
        afterFirstFlush.Should().Equal(stored.Version, stored.Version);
    }

    [Fact]
    public async Task TransientRetry_DoesNotDuplicateRows()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        var attempts = 0;

        var result = await host.SendAsync(
            new ChangeCourse(_id, (course, _) =>
            {
                course.AddLesson(LessonId.New(), $"Attempt {++attempts}");
                return attempts == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : ValueTask.FromResult(Result.Success());
            }),
            _ct);

        result.ShouldSucceed();
        attempts.Should().Be(2);
        (await host.StoredAsync(_id, _ct))!.LessonRows.Select(lesson => lesson.Topic).Should().BeEquivalentTo("Lesson", "Attempt 2");
    }

    private static async Task<string> TopicAsync(CourseContext context, CancellationToken ct) =>
        await context.Set<LessonData>().AsNoTracking().Select(data => data.Topic).SingleAsync(ct).ConfigureAwait(true);

    private async ValueTask<Result> RenameAsync(ICourseRepository courses, string title, CancellationToken ct)
    {
        var course = (await courses.FindAsync(_id, ct).ConfigureAwait(true))!;
        course.Rename(title);
        await courses.UpdateAsync(course, ct).ConfigureAwait(true);
        return Result.Success();
    }

    // Changes the root, the one lesson, and adds a lesson.
    private void ChangeEverything(Course course)
    {
        course.Rename("Renamed");
        course.RenameLesson(_lesson, "Renamed lesson");
        course.AddLesson(LessonId.New(), "Added lesson");
    }

    private async Task ShouldBeUnchangedAsync(UnitOfWorkHost host)
    {
        var stored = (await host.StoredAsync(_id, _ct).ConfigureAwait(true))!;
        stored.Title.Should().Be("Course");
        stored.LessonRows.Select(lesson => lesson.Topic).Should().Equal("Lesson");
    }

    private Task<string> SeedAsync()
    {
        var course = Course.Create(_id, "Course");
        course.AddLesson(_lesson, "Lesson");
        return UnitOfWorkHost.SeedAsync(postgres, _tenant, course, _ct);
    }
}
