using YAF.Domain;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SessionCloseTests
{
    private static readonly Money s_price = new(49.00m, Currency.FromCode("EUR").Value);
    private static readonly DateTimeOffset s_start = new(2027, 5, 12, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset s_end = s_start.AddHours(1);

    [Fact]
    public void Close_PublishedSessionThatHasEnded_BecomesClosedAndRaisesNothing()
    {
        var session = Published(scheduled: true);

        session.Close(s_end).ShouldSucceed();

        session.Status.Should().Be(SessionStatus.Closed);
        session.DomainEvents.Should().BeEmpty();
        AggregateAssert.InvariantsHold(session);
    }

    [Fact]
    public void Close_RunningSession_FailsWithNotFinished()
    {
        var session = Published(scheduled: true);

        var result = session.Close(s_end.AddTicks(-1));

        result.ShouldFailWith(Session.Errors.NotFinished);
        session.Status.Should().Be(SessionStatus.Published);
    }

    [Fact]
    public void Close_UnscheduledSession_FailsWithNotFinished()
    {
        var session = Published(scheduled: false);

        var result = session.Close(s_end);

        result.ShouldFailWith(Session.Errors.NotFinished);
    }

    [Fact]
    public void Close_Draft_FailsWithNotFinished()
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price, Schedule()).ShouldSucceed();

        var result = session.Close(s_end);

        result.ShouldFailWith(Session.Errors.NotFinished);
        session.Status.Should().Be(SessionStatus.Draft);
    }

    [Fact]
    public void Close_Cancelled_FailsWithNotFinished()
    {
        var session = Published(scheduled: true);
        session.Cancel().ShouldSucceed();

        var result = session.Close(s_end);

        result.ShouldFailWith(Session.Errors.NotFinished);
        session.Status.Should().Be(SessionStatus.Cancelled);
    }

    [Fact]
    public void Close_Closed_FailsWithNotFinished()
    {
        var session = Published(scheduled: true);
        session.Close(s_end).ShouldSucceed();

        var result = session.Close(s_end);

        result.ShouldFailWith(Session.Errors.NotFinished);
        session.Status.Should().Be(SessionStatus.Closed);
    }

    [Fact]
    public void Cancel_Closed_FailsWithNotCancellable()
    {
        var session = Published(scheduled: true);
        session.Close(s_end).ShouldSucceed();

        var result = session.Cancel();

        result.ShouldFailWith(Session.Errors.NotCancellable);
    }

    [Fact]
    public void Publish_Closed_FailsWithNotPublishable()
    {
        var session = Published(scheduled: true);
        session.Close(s_end).ShouldSucceed();

        var result = session.Publish();

        result.ShouldFailWith(Session.Errors.NotPublishable);
        session.Status.Should().Be(SessionStatus.Closed);
    }

    [Fact]
    public void ReserveSeat_OnAClosedSession_FailsWithNotOpen()
    {
        var session = Published(scheduled: true);
        session.Close(s_end).ShouldSucceed();

        var result = session.ReserveSeat(RegistrationId.New());

        result.ShouldFailWith(Session.Errors.NotOpen);
    }

    private static Period Schedule() => Period.Create(s_start, s_end).ShouldSucceed();

    private static Session Published(bool scheduled)
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price, scheduled ? Schedule() : null)
            .ShouldSucceed();
        session.Publish().ShouldSucceed();
        ((IAggregateRoot)session).DequeueDomainEvents();
        return session;
    }
}
