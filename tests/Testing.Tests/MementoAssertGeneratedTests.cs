using Testing.Tests.Fixtures;
using YAF.Domain;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Testing.Tests;

public sealed class MementoAssertGeneratedTests
{
    [Fact]
    public void RoundTrips_GeneratedDataClass_Passes()
    {
        var act = () => MementoAssert.RoundTrips<FairData>();

        act.Should().NotThrow();
    }

    [Fact]
    public void RoundTrips_RestoreForgetsAMember_ThrowsNamingIt()
    {
        var act = () => MementoAssert.RoundTrips<ForgetfulFairData>();

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Title'").And.Contain(nameof(Fair));
    }

    [Fact]
    public void RoundTrips_ChildLost_ThrowsNamingTheCollection()
    {
        var act = () => MementoAssert.RoundTrips<ChildLosingFairData>();

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Stands[").And.Contain("missing");
    }

    [Fact]
    public void RoundTrips_UnfillableMemberType_ThrowsPointingToTheFactoryOverload()
    {
        var act = () => MementoAssert.RoundTrips<KioskData>();

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Website'").And.Contain("MementoAssert.RoundTrips(entity, mementoFactory)");
    }

    [Fact]
    public void RoundTrips_NoOriginator_ThrowsNamingTheDataClass()
    {
        var act = () => MementoAssert.RoundTrips<ShowcaseData>();

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain(nameof(ShowcaseData)).And.Contain("MementoAssert.RoundTrips(entity, mementoFactory)");
    }
}

// An aggregate with members of several types and a child collection. RoundTrips<TData>() fills every member, so no member can choose a
// flaw as Booking's Flaw does: the fair restores wrongly from the two flawed data classes below instead.
internal sealed class Fair : AggregateRoot<BookingId, Fair, Fair.IMemento>, IOriginator<Fair, Fair.IMemento>
{
    private readonly List<Stand> _stands = [];
    private string _title = string.Empty;
    private ShowcaseTier _tier = ShowcaseTier.Standard;
    private ShowcaseState? _state;
    private Money? _price;

    private Fair(BookingId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento
    {
        string Title { get; set; }

        ShowcaseTier Tier { get; set; }

        ShowcaseState? State { get; set; }

        Money? Price { get; set; }

        IList<Stand.IMemento> Stands { get; }

        Stand.IMemento NewStand();
    }

    public static Fair Restore(IMemento memento)
    {
        var fair = new Fair(BookingId.From(memento.Id));
        fair.RestoreFrom(memento);
        return fair;
    }

    protected override void SnapshotCore(IMemento memento)
    {
        memento.Title = _title;
        memento.Tier = _tier;
        memento.State = _state;
        memento.Price = _price;
        MementoCollections.Sync(memento.Stands, _stands, memento.NewStand);
    }

    protected override void RestoreCore(IMemento memento)
    {
        _title = memento is ForgetfulFairData ? string.Empty : memento.Title;
        _tier = memento.Tier;
        _state = memento.State;
        _price = memento.Price;
        if (memento is not ChildLosingFairData)
        {
            _stands.AddRange(memento.Stands.Select(Stand.Restore));
        }
    }
}

// The child entity of a Fair.
internal sealed class Stand : Entity<BookingLineId, Stand, Stand.IMemento>, IOriginator<Stand, Stand.IMemento>
{
    private int _number;

    private Stand(BookingLineId id)
        : base(id)
    {
    }

    internal interface IMemento : IOwnedEntityMemento
    {
        int Number { get; set; }
    }

    public static Stand Restore(IMemento memento)
    {
        var stand = new Stand(BookingLineId.From(memento.Id));
        stand.RestoreFrom(memento);
        return stand;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Number = _number;

    protected override void RestoreCore(IMemento memento) => _number = memento.Number;
}

// An aggregate with a member of a type that RoundTrips<TData>() does not fill.
internal sealed class Kiosk : AggregateRoot<BookingId, Kiosk, Kiosk.IMemento>, IOriginator<Kiosk, Kiosk.IMemento>
{
    private Uri? _website;

    private Kiosk(BookingId id)
        : base(id)
    {
    }

    internal interface IMemento : IAggregateMemento
    {
        Uri? Website { get; set; }
    }

    public static Kiosk Restore(IMemento memento)
    {
        var kiosk = new Kiosk(BookingId.From(memento.Id));
        kiosk.RestoreFrom(memento);
        return kiosk;
    }

    protected override void SnapshotCore(IMemento memento) => memento.Website = _website;

    protected override void RestoreCore(IMemento memento) => _website = memento.Website;
}

[MementoData]
internal sealed partial class FairData : Fair.IMemento;

// Fair forgets its title when it restores from this data class.
[MementoData]
internal sealed partial class ForgetfulFairData : Fair.IMemento;

// Fair loses its stands when it restores from this data class.
[MementoData]
internal sealed partial class ChildLosingFairData : Fair.IMemento;

[MementoData]
internal sealed partial class StandData : Stand.IMemento;

[MementoData]
internal sealed partial class KioskData : Kiosk.IMemento;
