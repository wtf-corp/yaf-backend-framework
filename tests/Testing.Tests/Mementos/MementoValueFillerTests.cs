using System.Reflection;
using Testing.Tests.Fixtures;
using YAF.Domain.Mementos;
using YAF.Testing;
using YAF.Testing.Mementos;

namespace Testing.Tests.Mementos;

public sealed class MementoValueFillerTests
{
    // The settable members the domain owns (02 §5): the memento's own, and of the base contracts the id, the version and the data subject.
    private static readonly PropertyInfo[] s_domainMembers =
    [
        .. typeof(Showcase.IMemento).GetProperties().Where(member => member.CanWrite),
        typeof(IEntityMemento).GetProperty(nameof(IEntityMemento.Id))!,
        typeof(IVersionedMemento).GetProperty(nameof(IVersionedMemento.Version))!,
        typeof(IDataSubjectOwnedMemento).GetProperty(nameof(IDataSubjectOwnedMemento.DataSubjectId))!,
    ];

    // The members persistence fills (02 §5): the tenant, the stamps and the deletion.
    private static readonly PropertyInfo[] s_persistenceMembers =
    [
        .. typeof(ITenantOwnedMemento).GetProperties(),
        .. typeof(IStampedMemento).GetProperties(),
        .. typeof(ISoftDeletableMemento).GetProperties(),
    ];

    [Fact]
    public void Fill_EveryAllowedMemberType_GetsADistinctNonDefaultValue()
    {
        var data = new ShowcaseData();

        MementoValueFiller.Fill(data, typeof(Showcase.IMemento));

        MembersWithTheirDefault(s_domainMembers, data).Should().BeEmpty();
        s_domainMembers.Select(member => member.GetValue(data)).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Fill_PersistenceMembers_StayDefault()
    {
        var data = new ShowcaseData();

        MementoValueFiller.Fill(data, typeof(Showcase.IMemento));

        MembersWithTheirDefault(s_persistenceMembers, data).Should().Equal(s_persistenceMembers.Select(member => member.Name));
    }

    [Fact]
    public void Fill_ChildCollection_GetsOneChildThroughTheFactory()
    {
        var data = new ShowcaseData();

        MementoValueFiller.Fill(data, typeof(Showcase.IMemento));

        var exhibit = data.ExhibitRows.Should().ContainSingle().Subject;
        exhibit.Number.Should().NotBe(0);
        exhibit.Id.Should().NotBeEmpty().And.NotBe(data.Id);
    }

    [Fact]
    public void Fill_UnfillableType_ThrowsNamingTheMember()
    {
        var data = new UnfillableData();

        var act = () => MementoValueFiller.Fill(data, typeof(Unfillable.IMemento));

        act.Should().Throw<YafAssertionException>()
            .Which.Message.Should().Contain("'Website'").And.Contain("MementoAssert.RoundTrips(entity, mementoFactory)");
    }

    // The names of the members whose value is still the one a new data class has.
    private static IEnumerable<string> MembersWithTheirDefault(IEnumerable<PropertyInfo> members, ShowcaseData data) =>
        members.Where(member => Equals(member.GetValue(data), member.GetValue(new ShowcaseData()))).Select(member => member.Name);
}
