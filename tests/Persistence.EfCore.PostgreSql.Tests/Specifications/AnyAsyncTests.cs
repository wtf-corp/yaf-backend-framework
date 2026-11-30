using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain.Specifications;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Specifications;

// AnyAsync of the repository base on PostgreSQL (05 §3): a specification over the memento's typed members queries the store's columns.
[Trait("Category", "Docker")]
public sealed class AnyAsyncTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task AnyAsync_UsesTheTranslatedSpecification()
    {
        var id = CourseId.New();
        var connectionString = await UnitOfWorkHost.SeedAsync(postgres, _tenant, Course.Create(id, "Course"), _ct);
        using var host = new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var repository = new CourseQueries(
            scope.ServiceProvider.GetRequiredService<CourseContext>(), scope.ServiceProvider.GetRequiredService<IAggregateTracker>());

        var draftLecture = await repository.HasAsync(
            new Where(course => course.Id == id.Value && course.Status == CourseStatus.Draft && course.Format == CourseFormat.Lecture), _ct);
        var open = await repository.HasAsync(new Where(course => course.Status == CourseStatus.Open), _ct);

        draftLecture.Should().BeTrue();
        open.Should().BeFalse();
    }

    private sealed class Where(Expression<Func<Course.IMemento, bool>> expression) : Specification<Course.IMemento>
    {
        public override Expression<Func<Course.IMemento, bool>> ToExpression() => expression;
    }

    // A repository that exposes AnyAsync, as an app's intention-revealing method would use it.
    private sealed class CourseQueries(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker)
    {
        public ValueTask<bool> HasAsync(Specification<Course.IMemento> specification, CancellationToken ct) => AnyAsync(specification, ct);

        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
