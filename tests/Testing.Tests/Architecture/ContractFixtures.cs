using Testing.Tests.Fixtures;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Core.Messaging;

namespace Testing.Tests.Architecture.Contracts;

// The integration event contracts that ContractRulesTests finds when it runs the contract rules of ADR-0048 over this assembly. None is
// marked [IntegrationEvent], so that ContractAssertTests, which approves every marked contract of this assembly, does not list them.

// A typed id of YAF.Core.
internal sealed record SpeakerInvited(UserId Speaker) : IIntegrationEvent;

// A typed id of YAF.Core, nullable.
internal sealed record HallOpened(TenantId? Tenant) : IIntegrationEvent;

// Typed ids of YAF.Core as a type argument.
internal sealed record PanelFormed(List<UserId> Panellists) : IIntegrationEvent;

// A typed id of this assembly.
internal sealed record StandBooked(BookingId Booking) : IIntegrationEvent;

// A typed id that the derived contract inherits.
internal abstract record BoothEvent(UserId Exhibitor) : IIntegrationEvent;

internal sealed record BoothMoved(UserId Exhibitor, string Hall) : BoothEvent(Exhibitor);

// A typed id in a type nested in the contract.
internal sealed record ProgrammePublished(IReadOnlyList<ProgrammePublished.Slot> Slots) : IIntegrationEvent
{
    internal sealed record Slot(UserId Speaker, string Room);
}

// Keeps the rules: plain ids.
internal sealed record HallClosed(Guid HallId, Guid? ClosedBy, string Hall) : IIntegrationEvent;

// Both a job and a contract.
internal sealed record HallCleaned(string Hall) : IJob, IIntegrationEvent;

// Keeps the rules: a contract with the same members as the job ContractRulesTests.ReopenHall, in a namespace of its own.
internal sealed record HallReopened(string Hall) : IIntegrationEvent;

// Keeps the rules: plain ids, with a typed id only in a lambda and an iterator, which the compiler keeps in nested classes of its own.
internal sealed record PosterHung(Guid PresenterId) : IIntegrationEvent
{
    public Func<bool> IsPresentedBy(UserId presenter) => () => presenter.Value == PresenterId;

    public IEnumerable<UserId> Presenters()
    {
        yield return UserId.From(PresenterId);
    }
}
