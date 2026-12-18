using YAF.Domain;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions.Events;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SessionCancelTests
{
    private static readonly Money s_price = new(49.00m, Currency.FromCode("EUR").Value);

    [Fact]
    public void Cancel_Published_BecomesCancelled()
    {
        var session = Published();

        session.Cancel().ShouldSucceed();

        session.Status.Should().Be(SessionStatus.Cancelled);
        AggregateAssert.InvariantsHold(session);
    }

    [Fact]
    public void Cancel_Published_RaisesSessionCancelled()
    {
        var session = Published();

        session.Cancel().ShouldSucceed();

        DomainEventAssert.Raised<SessionCancelled>(session).SessionId.Should().Be(session.Id);
    }

    [Fact]
    public void Cancel_Draft_FailsWithNotCancellable()
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price).ShouldSucceed();

        var result = session.Cancel();

        result.ShouldFailWith(Session.Errors.NotCancellable);
        session.Status.Should().Be(SessionStatus.Draft);
    }

    [Fact]
    public void Cancel_Cancelled_FailsWithNotCancellableAndRaisesNothing()
    {
        var session = Published();
        session.Cancel().ShouldSucceed();
        ((IAggregateRoot)session).DequeueDomainEvents();

        var result = session.Cancel();

        result.ShouldFailWith(Session.Errors.NotCancellable);
        session.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void ReserveSeat_OnACancelledSession_FailsWithNotOpen()
    {
        var session = Published();
        session.Cancel().ShouldSucceed();

        var result = session.ReserveSeat(RegistrationId.New());

        result.ShouldFailWith(Session.Errors.NotOpen);
        session.Seats.Should().BeEmpty();
    }

    [Fact]
    public void Publish_Cancelled_FailsWithAlreadyPublished()
    {
        var session = Published();
        session.Cancel().ShouldSucceed();

        var result = session.Publish();

        result.ShouldFailWith(Session.Errors.AlreadyPublished);
        session.Status.Should().Be(SessionStatus.Cancelled);
    }

    private static Session Published()
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        return session;
    }
}
