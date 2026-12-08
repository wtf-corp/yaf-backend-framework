using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;
using YAF.Samples.Conference.Catalog.Application.Tests.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.ListSpeakers;

public sealed class ListSpeakersHandlerTests
{
    private readonly InMemorySessionReadModel _sessions = new();
    private readonly ListSpeakersHandler _handler;

    public ListSpeakersHandlerTests() => _handler = new ListSpeakersHandler(_sessions);

    [Fact]
    public async Task Handle_UnknownSession_FailsWithNotFoundAsync()
    {
        var result = await _handler.HandleAsync(new ListSpeakersQuery(SessionId.New(), 0, 10), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Handle_Known_ReturnsTheSpeakersByFamilyNameAsync()
    {
        var session = SessionWithSpeakers("Lovelace", "Babbage", "Hopper");

        var response = (await _handler.HandleAsync(new ListSpeakersQuery(session, 0, 10), TestContext.Current.CancellationToken)).ShouldSucceed();

        response.Items.Select(speaker => speaker.FamilyName).Should().Equal("Babbage", "Hopper", "Lovelace");
        response.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_PageShorterThanTheList_HasMoreAsync()
    {
        var session = SessionWithSpeakers("Lovelace", "Babbage", "Hopper");

        var first = (await _handler.HandleAsync(new ListSpeakersQuery(session, 0, 2), TestContext.Current.CancellationToken)).ShouldSucceed();
        var last = (await _handler.HandleAsync(new ListSpeakersQuery(session, 2, 2), TestContext.Current.CancellationToken)).ShouldSucceed();

        first.Items.Select(speaker => speaker.FamilyName).Should().Equal("Babbage", "Hopper");
        first.HasMore.Should().BeTrue();
        last.Items.Select(speaker => speaker.FamilyName).Should().Equal("Lovelace");
        last.HasMore.Should().BeFalse();
    }

    [Theory]
    [InlineData(-5, 0, 0, 1)]
    [InlineData(0, 1000, 0, ListSpeakersQuery.MaxLimit)]
    public async Task Handle_OutOfRangePaging_IsClampedAsync(int offset, int limit, int expectedFirst, int expectedCount)
    {
        var session = SessionWithSpeakers([.. Enumerable.Range(0, ListSpeakersQuery.MaxLimit + 1).Select(index => $"Family{index:D3}")]);

        var response = (await _handler.HandleAsync(new ListSpeakersQuery(session, offset, limit), TestContext.Current.CancellationToken))
            .ShouldSucceed();

        response.Items.Should().HaveCount(expectedCount);
        response.Items[0].FamilyName.Should().Be($"Family{expectedFirst:D3}");
        response.HasMore.Should().BeTrue();
    }

    private SessionId SessionWithSpeakers(params string[] familyNames)
    {
        var session = new GetSessionResponse(SessionId.New(), "Speakers", 12, "workshop", 0m, "EUR");
        _sessions.Add(session);
        _sessions.AddSpeakers(session.Id, [.. familyNames.Select(family => new SpeakerResponse(SpeakerId.New(), null, null, family))]);
        return session.Id;
    }
}
