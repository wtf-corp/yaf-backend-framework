using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// The first consumer of CourseRequestedV1: stores the course by sending the request the event names through the dispatcher, which joins the
// handler's unit of work, and returns that request's result, or a failure after it when the event names this consumer. The registry of this
// assembly registers it in every host that adds the assembly's handlers, and those hosts validate on build without a recorder, so the
// recorder is resolved when the handler runs, which happens only in InboxHost.
[Consumer(Name)]
internal sealed class StoreCourseOnCourseRequested(IDispatcher dispatcher, IExecutionContextAccessor accessor, IServiceProvider services)
    : IIntegrationEventHandler<CourseRequestedV1>
{
    public const string Name = "tests.inbox.store-course";

    public async ValueTask<Result> HandleAsync(CourseRequestedV1 e, MessageContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(e);
        var recorder = services.GetRequiredService<InboxRecorder>();
        recorder.Started(e.CourseId, Name, accessor.Current);
        var course = CourseId.From(e.CourseId);
        var sent = e.Request switch
        {
            CourseRequest.SystemOnly => await dispatcher.SendAsync(new StoreCourseHandler.Command(course, e.Title), ct).ConfigureAwait(false),
            CourseRequest.UserScoped => await dispatcher.SendAsync(new StoreCourseAsUserHandler.Command(course, e.Title), ct).ConfigureAwait(false),
            _ => await dispatcher.SendAsync(new EnrolCourseHandler.Command(course, e.Title), ct).ConfigureAwait(false),
        };
        recorder.Sent(e.CourseId, sent);
        return sent.IsSuccess && e.FailIn == Name ? Result.Failure(CourseErrors.Refused.ToError()) : sent;
    }
}
