using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain.Specifications;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Paging;

// ListAsync of the repository base on PostgreSQL (05 §3): the translated specification filters in the store, the rows come in id order,
// and the page is clamped to the application's PagingOptions.MaxLimit. Each test stores its courses in a database of its own.
[Trait("Category", "Docker")]
public sealed class PagingTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly Where s_all = new(_ => true);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task List_OrdersByIdLast()
    {
        var ids = Enumerable.Range(0, 5).Select(_ => CourseId.New()).Reverse().ToList();
        using var services = await SeedAsync([.. ids.Select(id => Course.Create(id, "Course"))]);
        var expected = ids.Select(id => id.Value).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToList();

        var first = await ListAsync(services, s_all, new Page(0, 3));
        var rest = await ListAsync(services, s_all, new Page(3, 3));

        first.Select(course => course.Id.Value).Should().Equal(expected.Take(3));
        rest.Select(course => course.Id.Value).Should().Equal(expected.Skip(3));
    }

    [Fact]
    public async Task List_FiltersWithTheSpecification()
    {
        var algebra = CourseId.New();
        using var services = await SeedAsync([Course.Create(CourseId.New(), "Geometry"), Course.Create(algebra, "Algebra")]);

        var courses = await ListAsync(services, new Where(course => course.Title == "Algebra"), new Page(0, 10));

        courses.Should().ContainSingle().Which.Id.Should().Be(algebra);
    }

    [Fact]
    public async Task List_ClampsTheLimitToTheConfiguredMaximum()
    {
        using var services = await SeedAsync(
            [Course.Create(CourseId.New(), "A"), Course.Create(CourseId.New(), "B"), Course.Create(CourseId.New(), "C")], maxLimit: 2);

        var above = await ListAsync(services, s_all, new Page(0, 100));
        var below = await ListAsync(services, s_all, new Page(-1, 0));

        above.Should().HaveCount(2);
        below.Should().ContainSingle();
    }

    [Fact]
    public async Task List_AfterRemoveInTheSameScope_LeavesItOut()
    {
        var kept = CourseId.New();
        var removed = CourseId.New();
        using var services = await SeedAsync([Course.Create(kept, "Kept"), Course.Create(removed, "Removed")]);
        using var scope = services.CreateScope();
        var repository = new CourseList(
            scope.ServiceProvider.GetRequiredService<CourseContext>(), scope.ServiceProvider.GetRequiredService<IAggregateTracker>());

        await repository.RemoveAsync((await repository.FindAsync(removed, _ct))!, _ct);
        var courses = await repository.PageAsync(s_all, new Page(0, 10), _ct);
        var found = await repository.FindAsync(removed, _ct);

        courses.Should().ContainSingle().Which.Id.Should().Be(kept);
        found.Should().BeNull();
    }

    private static async Task<IReadOnlyList<Course>> ListAsync(ServiceProvider services, Where specification, Page page)
    {
        using var scope = services.CreateScope();
        var repository = new CourseList(
            scope.ServiceProvider.GetRequiredService<CourseContext>(), scope.ServiceProvider.GetRequiredService<IAggregateTracker>());
        return await repository.PageAsync(specification, page, TestContext.Current.CancellationToken).ConfigureAwait(true);
    }

    // Creates a database, migrates it as the migrator and stores the courses as the runtime role; returns the services of an app on it as
    // the runtime role, with paging configured when given.
    private async Task<ServiceProvider> SeedAsync(Course[] courses, int? maxLimit = null)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"paging_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        if (maxLimit is { } limit)
        {
            builder.Services.Configure<PagingOptions>(options => options.MaxLimit = limit);
        }

        var services = builder.Services.BuildServiceProvider();
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        context.AddRange(courses.Select(course =>
        {
            var data = new CourseData();
            course.Snapshot(data);
            return data;
        }));
        await context.SaveChangesAsync(_ct).ConfigureAwait(true);
        return services;
    }

    private sealed class Where(Expression<Func<Course.IMemento, bool>> expression) : Specification<Course.IMemento>
    {
        public override Expression<Func<Course.IMemento, bool>> ToExpression() => expression;
    }

    // A repository that exposes ListAsync, as an app's intention-revealing method would use it.
    private sealed class CourseList(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        public ValueTask<IReadOnlyList<Course>> PageAsync(Specification<Course.IMemento> specification, Page page, CancellationToken ct)
            => ListAsync(specification, page, ct);

        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
