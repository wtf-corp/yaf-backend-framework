using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// The second consumer of CourseRequestedV1: publishes CourseOpenedV1 with the course's title through the outbox, in the handler's unit of
// work, and fails after it when the event names this consumer. As StoreCourseOnCourseRequested, it resolves the recorder, and the publisher
// that only a host with messaging has, when it runs.
[Consumer(Name)]
internal sealed class AnnounceCourseOnCourseRequested(IExecutionContextAccessor accessor, IServiceProvider services)
    : IIntegrationEventHandler<CourseRequestedV1>
{
    public const string Name = "tests.inbox.announce-course";

    public ValueTask<Result> HandleAsync(CourseRequestedV1 e, MessageContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        services.GetRequiredService<InboxRecorder>().Started(e.CourseId, Name, accessor.Current);
        services.GetRequiredService<IIntegrationEventPublisher>().Publish(new CourseOpenedV1(e.Title));
        return ValueTask.FromResult(e.FailIn == Name ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success());
    }
}
