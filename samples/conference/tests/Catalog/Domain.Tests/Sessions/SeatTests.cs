using System.Reflection;
using YAF.Core.Classification;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

public sealed class SeatTests
{
    [Fact]
    public void Create_KeepsItsIdAndTheRegistrationItIsFor()
    {
        var id = SeatId.New();
        var registrationId = RegistrationId.New();

        var seat = Seat.Create(id, registrationId);

        seat.Id.Should().Be(id);
        seat.RegistrationId.Should().Be(registrationId);
    }

    [Fact]
    public void Create_WithADefaultId_Throws()
    {
        var act = () => Seat.Create(default, RegistrationId.New());

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_ForADefaultRegistration_Throws()
    {
        var act = () => Seat.Create(SeatId.New(), default);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Restore_FromAMemento_GivesTheSameSeat()
    {
        var seat = Seat.Create(SeatId.New(), RegistrationId.New());
        var memento = new SeatMemento();
        seat.Snapshot(memento);

        var restored = Seat.Restore(memento);

        restored.Id.Should().Be(seat.Id);
        restored.RegistrationId.Should().Be(seat.RegistrationId);
    }

    [Fact]
    public void Memento_RoundTrips()
    {
        var seat = Seat.Create(SeatId.New(), RegistrationId.New());

        MementoAssert.RoundTrips(seat, () => new SeatMemento());
    }

    [Fact]
    public void Memento_ClassifiesTheRegistrationIdAsPublic()
    {
        var registrationId = typeof(Seat.IMemento).GetProperty(nameof(Seat.IMemento.RegistrationId))!;

        registrationId.GetCustomAttribute<PublicDataAttribute>().Should().NotBeNull();
    }
}
