using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.AddSpeaker;

public sealed class AddSpeakerHandlerTests
{
    private readonly ListTracker _tracker = new();
    private readonly InMemorySessionRepository _sessions;
    private readonly AddSpeakerHandler _handler;

    public AddSpeakerHandlerTests()
    {
        _sessions = new InMemorySessionRepository(_tracker);
        _handler = new AddSpeakerHandler(_sessions);
    }

    [Fact]
    public async Task Handle_Valid_AddsTheSpeakerAsync()
    {
        var session = await StoredSessionAsync();

        var response = (await _handler.HandleAsync(Command(session.Id, 1), TestContext.Current.CancellationToken)).ShouldSucceed();

        var speaker = _sessions.Stored.Should().ContainSingle().Subject.Speakers.Should().ContainSingle().Subject;
        speaker.Id.Should().Be(response.Id);
        speaker.Email.Value.Should().Be(SyntheticData.Email(1, "speaker"));
        (speaker.GivenName, speaker.FamilyName).Should().Be(("Ada", "Lovelace"));
    }

    [Fact]
    public async Task Handle_UnknownSession_FailsWithNotFoundAsync()
    {
        var result = await _handler.HandleAsync(Command(SessionId.New(), 1), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Handle_SameEmailTwice_FailsWithDuplicateAsync()
    {
        var session = await StoredSessionAsync();
        (await _handler.HandleAsync(Command(session.Id, 1), TestContext.Current.CancellationToken)).ShouldSucceed();

        var result = await _handler.HandleAsync(Command(session.Id, 1), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.SpeakerDuplicate);
        session.Speakers.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_InvalidEmail_FailsAndAddsNothingAsync()
    {
        var session = await StoredSessionAsync();

        var result = await _handler.HandleAsync(Command(session.Id, 1) with { Email = "not an address" }, TestContext.Current.CancellationToken);

        result.ShouldFailWith(ValueObjectErrors.InvalidEmailAddress);
        session.Speakers.Should().BeEmpty();
    }

    private static AddSpeakerCommand Command(SessionId session, int index) => new(session, SyntheticData.Email(index, "speaker"), "Ada", "Lovelace");

    private async Task<Session> StoredSessionAsync()
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Speakers", 30, SessionFormat.Talk, price).ShouldSucceed();
        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }
}
