using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// Stores a new course for a user who holds courses:enrol, so never for a consumer. Only the generated handler registry creates it, through
// dependency injection, which CA1812 does not see; its command is nested in it, and creating the command shows the analyzer that it is used.
internal sealed class EnrolCourseHandler(ICourseRepository courses) : IRequestHandler<EnrolCourseHandler.Command, Result>
{
    public async ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
    {
        await courses.AddAsync(Course.Create(request.Course, request.Title), ct).ConfigureAwait(false);
        return Result.Success();
    }

    [RequiresPermission("courses", "enrol")]
    internal sealed record Command(CourseId Course, string Title) : ICommand<Result>;
}
