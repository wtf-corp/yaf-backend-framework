using YAF.Samples.Conference.Catalog.Application.Sessions.EventHandlers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CancelSession;

public sealed class PublishSessionCancelledTests
{
    private static readonly DateTimeOffset s_cancelledAt = new(2027, 5, 1, 8, 30, 0, TimeSpan.Zero);

    private readonly RecordingIntegrationEventPublisher _publisher = new();

    [Fact]
    public async Task Handle_PublishesV1AndV2WithTheSessionsGuidKeyedBySessionAsync()
    {
        var session = SessionId.New();
        var handler = new PublishSessionCancelled(_publisher);

        var result = await handler.HandleAsync(new SessionCancelled(session) { OccurredAt = s_cancelledAt }, TestContext.Current.CancellationToken)
            .ConfigureAwait(true);

        result.ShouldSucceed();
        _publisher.Published().Select(published => published.Event).Should()
            .Equal(new SessionCancelledV1(session.Value), new SessionCancelledV2(session.Value, s_cancelledAt));
        _publisher.Published().Select(published => published.Options!.PartitionKey).Should().Equal(session.ToString(), session.ToString());
    }
}
