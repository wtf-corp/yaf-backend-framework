using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Pipeline;

// Breaks the rule that queries never write: it adds a course and saves, which the store must refuse. Only the generated handler registry
// creates it, through dependency injection, which CA1812 does not see; its query is nested in it, and creating the query shows the
// analyzer that it is used.
internal sealed class AddCourseInQueryHandler(ICourseRepository courses, CourseContext context) : IRequestHandler<AddCourseInQueryHandler.Query, Result>
{
    public async ValueTask<Result> HandleAsync(Query request, CancellationToken ct)
    {
        await courses.AddAsync(Course.Create(request.Course, "Added in a query"), ct).ConfigureAwait(false);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return Result.Success();
    }

    // The query whose handler writes. User-scoped: UnitOfWorkHost sends it as a user, so that the store, not the authorization step, is
    // what refuses the write.
    [UserScoped]
    internal sealed record Query(CourseId Course) : IQuery<Result>;
}
