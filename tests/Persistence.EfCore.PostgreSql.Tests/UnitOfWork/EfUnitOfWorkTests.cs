using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Errors;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The unit of work on PostgreSQL (04 §6, 05 §5): each test stores its own course in a database of its own, runs one command's work in a
// scope and reads the stored course in a new scope.
[Trait("Category", "Docker")]
public sealed class EfUnitOfWorkTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();

    [Fact]
    public async Task Execute_EventRaisesEvent_DispatchesInRounds()
    {
        List<string> seen = [];
        var reaction = new CourseChangedHandler.Reaction(async (call, courses, context, ct) =>
        {
            seen.Add(await StoredTitleAsync(context, ct).ConfigureAwait(true));
            return call < 3 ? await RenameAsync(courses, $"Round {call}", ct).ConfigureAwait(true) : Result.Success();
        });
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);

        var result = await ExecuteAsync(host, courses => RenameAsync(courses, "Round 0", _ct));

        result.ShouldSucceed();
        seen.Should().Equal("Round 0", "Round 1", "Round 2");
        (await StoredTitleAsync(host)).Should().Be("Round 2");
    }

    [Fact]
    public async Task Execute_FailedResult_RollsBack()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());

        var result = await ExecuteAsync(host, async courses =>
        {
            await RenameAsync(courses, "Renamed", _ct).ConfigureAwait(true);
            return Result.Failure(CourseErrors.Refused.ToError());
        });

        result.ShouldFailWith(CourseErrors.Refused);
        (await StoredTitleAsync(host)).Should().Be("Course");
    }

    [Fact]
    public async Task Execute_FailedEventHandler_RollsBack()
    {
        var reaction = new CourseChangedHandler.Reaction((_, _, _, _) => ValueTask.FromResult(Result.Failure(CourseErrors.Refused.ToError())));
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);

        var result = await ExecuteAsync(host, courses => RenameAsync(courses, "Renamed", _ct));

        result.ShouldFailWith(CourseErrors.Refused);
        reaction.Calls.Should().Be(1);
        (await StoredTitleAsync(host)).Should().Be("Course");
    }

    [Fact]
    public async Task Execute_CascadeBeyondTen_FailsWithDepthCode()
    {
        var reaction = new CourseChangedHandler.Reaction((call, courses, _, ct) => RenameAsync(courses, $"Round {call}", ct));
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);

        var result = await ExecuteAsync(host, courses => RenameAsync(courses, "Round 0", _ct));

        result.ShouldFailWith(ApplicationErrors.DomainEventDepthExceeded);
        reaction.Calls.Should().Be(10);
        (await StoredTitleAsync(host)).Should().Be("Course");
    }

    [Fact]
    public async Task Execute_CascadeOfTen_Commits()
    {
        var reaction = new CourseChangedHandler.Reaction((call, courses, _, ct) =>
            call < 10 ? RenameAsync(courses, $"Round {call}", ct) : ValueTask.FromResult(Result.Success()));
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);

        var result = await ExecuteAsync(host, courses => RenameAsync(courses, "Round 0", _ct));

        result.ShouldSucceed();
        (await StoredTitleAsync(host)).Should().Be("Round 9");
    }

    [Fact]
    public async Task Execute_ConcurrencyException_BecomesConflictException()
    {
        var connectionString = await SeedAsync();

        var execute = () => RenameOnAStaleReadAsync(connectionString);

        (await execute.Should().ThrowAsync<ConcurrencyConflictException>()).WithInnerException<DbUpdateConcurrencyException>();
    }

    [Fact]
    public async Task Execute_TransientFailure_RetriesWithAFreshlyLoadedAggregate()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        List<Course> attempts = [];

        var result = await ExecuteAsync(host, async courses =>
        {
            var course = await FindAsync(courses, _ct).ConfigureAwait(true);
            attempts.Add(course);
            course.Rename($"Attempt {attempts.Count}");
            await courses.UpdateAsync(course, _ct).ConfigureAwait(true);
            return attempts.Count == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : Result.Success();
        });

        result.ShouldSucceed();
        attempts.Should().HaveCount(2);
        attempts[1].Should().NotBeSameAs(attempts[0]);
        (await StoredTitleAsync(host)).Should().Be("Attempt 2");
    }

    [Fact]
    public async Task Execute_AfterFlush_SyncsTheVersion()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var course = await FindAsync(scope.ServiceProvider.GetRequiredService<ICourseRepository>(), _ct);
        var loaded = course.Version;
        course.Rename("Renamed");

        var result = await ExecuteAsync(scope, courses => UpdateAsync(courses, course));

        result.ShouldSucceed();
        course.Version.Should().NotBe(loaded);
        course.Version.Value.Should().Be(await StoredVersionAsync(host));
    }

    private async ValueTask<Result> RenameAsync(ICourseRepository courses, string title, CancellationToken ct)
    {
        var course = await FindAsync(courses, ct).ConfigureAwait(true);
        course.Rename(title);
        await courses.UpdateAsync(course, ct).ConfigureAwait(true);
        return Result.Success();
    }

    // Loads the course in one scope, lets another scope rename and commit it, then updates the stale course in the first scope.
    private async Task<Result> RenameOnAStaleReadAsync(string connectionString)
    {
        using var host = new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
        using var stale = host.CreateScope();
        var course = await FindAsync(stale.ServiceProvider.GetRequiredService<ICourseRepository>(), _ct).ConfigureAwait(true);
        (await ExecuteAsync(host, courses => RenameAsync(courses, "Changed by another scope", _ct)).ConfigureAwait(true)).ShouldSucceed();
        course.Rename("Changed on a stale read");
        return await ExecuteAsync(stale, courses => UpdateAsync(courses, course)).ConfigureAwait(true);
    }

    private async ValueTask<Result> UpdateAsync(ICourseRepository courses, Course course)
    {
        await courses.UpdateAsync(course, _ct).ConfigureAwait(true);
        return Result.Success();
    }

    private static async Task<string> StoredTitleAsync(CourseContext context, CancellationToken ct) =>
        await context.Courses.AsNoTracking().Select(data => data.Title).SingleAsync(ct).ConfigureAwait(true);

    private async Task<Course> FindAsync(ICourseRepository courses, CancellationToken ct) =>
        (await courses.FindAsync(_id, ct).ConfigureAwait(true))!;

    private async Task<Result> ExecuteAsync(UnitOfWorkHost host, Func<ICourseRepository, ValueTask<Result>> work)
    {
        using var scope = host.CreateScope();
        return await ExecuteAsync(scope, work).ConfigureAwait(true);
    }

    // Runs the work in the scope's unit of work, as the unit-of-work middleware runs a command.
    private async Task<Result> ExecuteAsync(IServiceScope scope, Func<ICourseRepository, ValueTask<Result>> work)
    {
        var courses = scope.ServiceProvider.GetRequiredService<ICourseRepository>();
        return await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ => work(courses), _ct).ConfigureAwait(true);
    }

    private async Task<string> StoredTitleAsync(UnitOfWorkHost host)
    {
        using var scope = host.CreateScope();
        return await StoredTitleAsync(scope.ServiceProvider.GetRequiredService<CourseContext>(), _ct).ConfigureAwait(true);
    }

    private async Task<Guid> StoredVersionAsync(UnitOfWorkHost host)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CourseContext>().Courses.AsNoTracking()
            .Select(data => data.Version).SingleAsync(_ct).ConfigureAwait(true);
    }

    private Task<string> SeedAsync() => UnitOfWorkHost.SeedAsync(postgres, _tenant, Course.Create(_id, "Course"), _ct);
}
