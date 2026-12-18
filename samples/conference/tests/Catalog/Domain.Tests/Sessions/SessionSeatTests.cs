using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SessionSeatTests
{
    private static readonly Money s_price = new(49.00m, Currency.FromCode("EUR").Value);

    [Fact]
    public void ReserveSeat_OnAPublishedSessionWithRoom_AddsASeatForTheRegistration()
    {
        var session = Published(capacity: 30);
        var registration = RegistrationId.New();

        var result = session.ReserveSeat(registration);

        result.ShouldSucceed();
        session.Seats.Should().ContainSingle().Which.RegistrationId.Should().Be(registration);
        AggregateAssert.InvariantsHold(session);
    }

    [Fact]
    public void ReserveSeat_WhenFull_FailsWithSeatLimitExceeded()
    {
        var session = Published(capacity: 1);
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();

        var result = session.ReserveSeat(RegistrationId.New());

        result.ShouldFailWith(Session.Errors.SeatLimitExceeded);
        session.Seats.Should().ContainSingle();
    }

    [Fact]
    public void ReserveSeat_OnADraft_FailsWithNotOpen()
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, s_price).ShouldSucceed();

        var result = session.ReserveSeat(RegistrationId.New());

        result.ShouldFailWith(Session.Errors.NotOpen);
        session.Seats.Should().BeEmpty();
    }

    // A request delivered twice reserves once (plan 0033, "Idempotence").
    [Fact]
    public void ReserveSeat_TwiceForOneRegistration_KeepsOneSeat()
    {
        var session = Published(capacity: 30);
        var registration = RegistrationId.New();
        session.ReserveSeat(registration).ShouldSucceed();
        var seat = session.Seats[0].Id;

        var result = session.ReserveSeat(registration);

        result.ShouldSucceed();
        session.Seats.Should().ContainSingle().Which.Id.Should().Be(seat);
    }

    [Fact]
    public void ReleaseSeat_RemovesTheSeatOfTheRegistration()
    {
        var session = Published(capacity: 30);
        var registration = RegistrationId.New();
        var other = RegistrationId.New();
        session.ReserveSeat(registration).ShouldSucceed();
        session.ReserveSeat(other).ShouldSucceed();

        var released = session.ReleaseSeat(registration);

        released.Should().BeTrue();
        session.Seats.Should().ContainSingle().Which.RegistrationId.Should().Be(other);
        AggregateAssert.InvariantsHold(session);
    }

    // A release of a seat that is not there succeeds and changes nothing (plan 0033, "Idempotence").
    [Fact]
    public void ReleaseSeat_ForARegistrationWithoutASeat_ChangesNothing()
    {
        var session = Published(capacity: 30);
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();

        var released = session.ReleaseSeat(RegistrationId.New());

        released.Should().BeFalse();
        session.Seats.Should().ContainSingle();
    }

    [Fact]
    public void Memento_RoundTripsWithSeats()
    {
        var session = Published(capacity: 30);
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();

        MementoAssert.RoundTrips(session, () => new SessionMemento());
    }

    private static Session Published(int capacity)
    {
        var session = Session.Create(SessionId.New(), "Domain modelling", capacity, SessionFormat.Talk, s_price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        return session;
    }
}
