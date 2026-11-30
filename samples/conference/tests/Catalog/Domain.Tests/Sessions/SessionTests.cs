using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SessionTests
{
    private static readonly Money s_price = new(49.00m, Currency.FromCode("EUR").Value);
    private static readonly DateTimeOffset s_start = new(2027, 5, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_EmptyTitle_FailsWithTitleRequired()
    {
        var result = Session.Create(SessionId.New(), " ", 30, SessionFormat.Talk, s_price);

        result.ShouldFailWith(Session.Errors.TitleRequired);
    }

    [Fact]
    public void Create_CapacityBelowOne_Fails()
    {
        var result = Session.Create(SessionId.New(), "Domain modelling", 0, SessionFormat.Talk, s_price);

        result.ShouldFailWith(Session.Errors.CapacityOutOfRange);
    }

    [Fact]
    public void Create_Valid_RaisesSessionCreated()
    {
        var id = SessionId.New();

        var session = Session.Create(id, "Domain modelling", 30, SessionFormat.Talk, s_price).ShouldSucceed();

        DomainEventAssert.Raised<SessionCreated>(session).SessionId.Should().Be(id);
        session.Status.Should().Be(SessionStatus.Draft);
        AggregateAssert.InvariantsHold(session);
    }

    [Fact]
    public void Memento_RoundTrips()
    {
        var schedule = Period.Create(s_start, s_start.AddHours(3)).Value;
        var session = Session.Create(SessionId.New(), "Event storming", 12, SessionFormat.Workshop, s_price, schedule).ShouldSucceed();

        MementoAssert.RoundTrips(session, () => new SessionMemento());
    }

    [Fact]
    public void SessionFormat_FromCode_FindsWorkshop()
    {
        var format = SessionFormat.FromCode("workshop").ShouldSucceed();

        format.Should().BeSameAs(SessionFormat.Workshop);
        format.MaxSpeakers.Should().Be(4);
    }
}
