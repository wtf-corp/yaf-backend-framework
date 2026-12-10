using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Messaging;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;

// A command handler that publishes through the outbox of its unit of work, as an app's does, and then succeeds or is refused, so that the
// unit of work commits or rolls back. Only the generated handler registry creates it; its command is nested in it. It resolves the publisher
// when it handles, not when it is created: the other hosts of this assembly register its handlers without messaging and validate them.
internal sealed class PublishHandler(IServiceProvider services) : IRequestHandler<PublishHandler.Command, Result>
{
    public ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
    {
        request.Publish(services.GetRequiredService<IIntegrationEventPublisher>());
        return ValueTask.FromResult(request.Refuse ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success());
    }

    // Publishes what the test's action publishes. User-scoped: the tests are about the outbox, not about which permission it needs.
    [UserScoped]
    internal sealed record Command(Action<IIntegrationEventPublisher> Publish, bool Refuse = false) : ICommand<Result>;
}
