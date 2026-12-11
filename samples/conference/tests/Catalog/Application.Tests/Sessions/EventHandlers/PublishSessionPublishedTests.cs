using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.EventHandlers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Testing;
using ContractSessionId = YAF.Samples.Conference.Contracts.Catalog.SessionId;
using SessionId = YAF.Samples.Conference.Catalog.Domain.Sessions.SessionId;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.EventHandlers;

public sealed class PublishSessionPublishedTests
{
    private static readonly DateTimeOffset s_start = new(2027, 5, 12, 9, 0, 0, TimeSpan.Zero);

    private readonly InMemorySessionRepository _sessions = new(new ListTracker());
    private readonly RecordingIntegrationEventPublisher _publisher = new();

    [Fact]
    public async Task Handle_PublishesTitleStartAndCapacityKeyedBySessionAsync()
    {
        var schedule = Period.Create(s_start, s_start.AddHours(1)).ShouldSucceed();
        var session = Session.Create(
                SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, new Money(49.00m, Currency.FromCode("EUR").Value), schedule)
            .ShouldSucceed();
        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        var handler = new PublishSessionPublished(_publisher, _sessions);

        var result = await handler.HandleAsync(new SessionPublished(session.Id), TestContext.Current.CancellationToken).ConfigureAwait(true);

        result.ShouldSucceed();
        var published = _publisher.Published().Should().ContainSingle().Subject;
        published.Event.Should().Be(new SessionPublishedV1(ContractSessionId.From(session.Id.Value), "Domain modelling", s_start, 30));
        published.Options!.PartitionKey.Should().Be(session.Id.ToString());
    }
}
