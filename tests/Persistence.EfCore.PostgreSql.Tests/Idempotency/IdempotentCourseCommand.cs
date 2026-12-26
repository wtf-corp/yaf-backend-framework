using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Pipeline;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

// Adds a course under the test's id with the test's title and returns its id, as an app's idempotent command does (04 §6). User-scoped:
// the rollback tests send it as a user, and they are about the transaction, not about which permission it needs.
[Idempotent]
[UserScoped]
internal sealed record IdempotentCourseCommand(CourseId Course, string Title) : ICommand<Result<CourseId>>
{
    // Creates the course and renames it, so that each run raises one CourseChanged, which the host's reaction counts and may refuse after
    // the handler has succeeded; the unit of work saves. It needs only what every host of this assembly registers.
    internal sealed class Handler(ICourseRepository courses) : IRequestHandler<IdempotentCourseCommand, Result<CourseId>>
    {
        public async ValueTask<Result<CourseId>> HandleAsync(IdempotentCourseCommand request, CancellationToken ct)
        {
            var course = Fixtures.Course.Create(request.Course, "Draft");
            course.Rename(request.Title);
            await courses.AddAsync(course, ct).ConfigureAwait(false);
            return Result<CourseId>.Success(request.Course);
        }
    }
}
