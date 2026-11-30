using Testing.Tests.Fixtures;
using YAF.Domain;
using YAF.Domain.Events;
using YAF.Domain.Mementos;

namespace Testing.Tests.Architecture;

// The misshapen aggregate and events that YafArchitectureShapeTests finds when it runs rule 3 of 15 §4 over this assembly. The classes of
// rule 4 are written by FixtureAssemblies instead: CA1515 keeps public types out of this assembly.

// Rule 3: an aggregate that anyone can create, through a public constructor, and change, through a public setter.
internal sealed class Turnstile : AggregateRoot<BookingId, Turnstile, Turnstile.IMemento>, IOriginator<Turnstile, Turnstile.IMemento>
{
    public Turnstile(BookingId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento;

    public int Passes { get; set; }

    public static Turnstile Restore(IMemento memento) => new(BookingId.From(memento.Id));

    public void Turn() => Raise(new TurnstileTurning(Id));

    public void Pass() => Raise(new TurnstilePassed(this));

    public void Lock() => Raise(new TurnstileLocked());

    public void Reset() => Raise(new TurnstileReset(Id));

    protected override void SnapshotCore(IMemento memento)
    {
    }

    protected override void RestoreCore(IMemento memento)
    {
    }
}

// Rule 3: named for what is happening, not for what happened.
internal sealed record TurnstileTurning(BookingId TurnstileId) : DomainEvent;

// Rule 3: carries the aggregate instead of its id.
internal sealed record TurnstilePassed(Turnstile Turnstile) : DomainEvent;

// Rule 3: no record.
internal sealed class TurnstileLocked : IDomainEvent
{
    Guid IDomainEvent.EventId => default;

    DateTimeOffset IDomainEvent.OccurredAt => default;
}

// Keeps rule 3: a record named with an irregular past participle.
internal sealed record TurnstileReset(BookingId TurnstileId) : DomainEvent;
