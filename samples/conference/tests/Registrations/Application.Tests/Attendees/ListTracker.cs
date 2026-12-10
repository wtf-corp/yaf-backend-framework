using YAF.Application.UnitOfWork;
using YAF.Domain;
using YAF.Domain.Events;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees;

/// <summary>Keeps the aggregates a repository tracks, as the tracker the unit of work reads does.</summary>
internal sealed class ListTracker : IAggregateTracker
{
    private readonly List<IAggregateRoot> _tracked = [];

    public IReadOnlyList<IAggregateRoot> Tracked => _tracked;

    public void Track(IAggregateRoot aggregate) => _tracked.Add(aggregate);

    public IReadOnlyList<IDomainEvent> DequeueDomainEvents() => [.. _tracked.SelectMany(aggregate => aggregate.DequeueDomainEvents())];

    public void Clear() => _tracked.Clear();
}
