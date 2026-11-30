using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The one domain event handler of the test assembly; what it does is the reaction the test gives its host. Only the generated handler
// registry creates it, through dependency injection, which CA1812 does not see; creating its nested reaction shows the analyzer that it
// is used.
internal sealed class CourseChangedHandler(CourseChangedHandler.Reaction reaction, ICourseRepository courses, CourseContext context)
    : IDomainEventHandler<CourseChanged>
{
    public ValueTask<Result> HandleAsync(CourseChanged domainEvent, CancellationToken ct) => reaction.HandleAsync(courses, context, ct);

    // What the handler does in one test, given the number of the call (1 for the first) and the scope's repository and context. The
    // default does nothing and succeeds.
    internal sealed class Reaction(Func<int, ICourseRepository, CourseContext, CancellationToken, ValueTask<Result>>? react = null)
    {
        public int Calls { get; private set; }

        public ValueTask<Result> HandleAsync(ICourseRepository courses, CourseContext context, CancellationToken ct)
        {
            Calls++;
            return react?.Invoke(Calls, courses, context, ct) ?? ValueTask.FromResult(Result.Success());
        }
    }
}
