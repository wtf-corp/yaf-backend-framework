using YAF.Core;
using YAF.Domain;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>A seat of a <see cref="Session"/> reserved for one registration: a child entity of the session.</summary>
public sealed partial class Seat : Entity<SeatId, Seat, Seat.IMemento>, IOriginator<Seat, Seat.IMemento>
{
    private Seat(SeatId id)
        : base(id)
    {
    }

    /// <summary>Gets the id of the registration the seat is reserved for.</summary>
    public RegistrationId RegistrationId { get; private set; }

    /// <summary>Creates a seat.</summary>
    /// <param name="id">The new seat's id, from <see cref="SeatId.New"/>.</param>
    /// <param name="registrationId">The id of the registration the seat is reserved for.</param>
    /// <returns>The seat.</returns>
    /// <exception cref="ArgumentException"><paramref name="id"/> or <paramref name="registrationId"/> is the default of its type.</exception>
    public static Seat Create(SeatId id, RegistrationId registrationId)
    {
        Guard.NotDefault(registrationId);

        return new(id) { RegistrationId = registrationId };
    }

    /// <summary>Restores a seat from its stored state, without checking it.</summary>
    /// <param name="memento">The stored state.</param>
    /// <returns>The seat.</returns>
    public static Seat Restore(IMemento memento)
    {
        Guard.NotNull(memento);
        var seat = new Seat(SeatId.From(memento.Id));
        seat.RestoreFrom(memento);
        return seat;
    }
}
