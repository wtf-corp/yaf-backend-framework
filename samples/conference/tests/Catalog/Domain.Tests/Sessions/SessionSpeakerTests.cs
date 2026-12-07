using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SessionSpeakerTests
{
    private static readonly Money s_price = new(49.00m, Currency.FromCode("EUR").Value);
    private static readonly EmailAddress s_first = EmailAddress.Create("speaker-0001@example.test").Value;
    private static readonly EmailAddress s_second = EmailAddress.Create("speaker-0002@example.test").Value;
    private static readonly EmailAddress s_third = EmailAddress.Create("speaker-0003@example.test").Value;

    [Fact]
    public void AddSpeaker_SameEmailTwice_FailsWithSpeakerDuplicate()
    {
        var session = Talk();
        session.AddSpeaker(SpeakerId.New(), s_first, "Given-0001", "Family-0001").ShouldSucceed();

        var result = session.AddSpeaker(SpeakerId.New(), s_first, "Given-0002", "Family-0002");

        result.ShouldFailWith(Session.Errors.SpeakerDuplicate);
        session.Speakers.Should().ContainSingle();
    }

    [Fact]
    public void AddSpeaker_RaisesNothingAndKeepsOrder()
    {
        var session = Talk();

        session.AddSpeaker(SpeakerId.New(), s_second, "Given-0002", "Family-0002").ShouldSucceed();
        session.AddSpeaker(SpeakerId.New(), s_first, "Given-0001", "Family-0001").ShouldSucceed();

        session.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<SessionCreated>();
        session.Speakers.Select(speaker => speaker.Email).Should().Equal(s_second, s_first);
        AggregateAssert.InvariantsHold(session);
    }

    [Fact]
    public void AddSpeaker_BeyondTheLimit_Fails()
    {
        var session = Talk();
        session.AddSpeaker(SpeakerId.New(), s_first, "Given-0001", "Family-0001").ShouldSucceed();
        session.AddSpeaker(SpeakerId.New(), s_second, "Given-0002", "Family-0002").ShouldSucceed();

        var result = session.AddSpeaker(SpeakerId.New(), s_third, "Given-0003", "Family-0003");

        result.ShouldFailWith(Session.Errors.SpeakerLimitExceeded);
        session.Speakers.Should().HaveCount(SessionFormat.Talk.MaxSpeakers);
    }

    [Fact]
    public void Memento_RoundTripsWithSpeakers()
    {
        var session = Talk();
        session.AddSpeaker(SpeakerId.New(), s_first, "Given-0001", "Family-0001").ShouldSucceed();
        session.AddSpeaker(SpeakerId.New(), s_second, "Given-0002", "Family-0002").ShouldSucceed();

        MementoAssert.RoundTrips(session, () => new SessionMemento());
    }

    private static Session Talk() => Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price).ShouldSucceed();
}
