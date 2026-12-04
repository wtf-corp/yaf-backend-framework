using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Pipeline;

// Load, change, update, as an app's command handler does; the unit of work saves. Only the generated handler registry creates it, through
// dependency injection, which CA1812 does not see; its command is nested in it, and creating the command shows the analyzer that it is used.
internal sealed class ChangeCourseHandler(ICourseRepository courses) : IRequestHandler<ChangeCourseHandler.Command, Result>
{
    public async ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
    {
        var course = (await courses.FindAsync(request.Course, ct).ConfigureAwait(false))!;
        var result = await request.Change(course, ct).ConfigureAwait(false);
        await courses.UpdateAsync(course, ct).ConfigureAwait(false);
        return result;
    }

    // Changes a stored course with the test's change. The change may send other requests in other scopes first, so that they commit while
    // this command's unit of work is open. User-scoped: UnitOfWorkHost sends it as a user, and the tests are about the unit of work, not
    // about which permission it needs.
    [UserScoped]
    internal sealed record Command(CourseId Course, Func<Course, CancellationToken, ValueTask<Result>> Change) : ICommand<Result>
    {
        // A command whose change is the action alone, which succeeds.
        public static Command Applying(CourseId course, Action<Course> change) =>
            new(course, (loaded, _) =>
            {
                change(loaded);
                return ValueTask.FromResult(Result.Success());
            });
    }
}
