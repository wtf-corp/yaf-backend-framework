using System.Linq.Expressions;
using YAF.Persistence.EfCore.Protection;

namespace Persistence.EfCore.Tests.Protection;

// 05 §6 (Read models); plan 0024, T11. The read-model helpers analyse the final Select of every row type they are given: a member filled from
// the stored text of a protected member must be marked [Protected], also when the row type has no other one, and a protected byte[] member
// is refused, since its clear value is no text. A Select whose whole body is a stored text, and a stored text inside a nested construction,
// are refused too (plan 0026, T5). The analysis reads the query's expression only, so an in-memory query stands in for EF Core.
// Each selector is kept in a variable, as a reusable projection is: YAF5001 sees only a lambda written in the Select, so for this one the
// helpers' check at run time is the guard.
public sealed class ProtectedProjectionTests
{
    private static readonly IQueryable<ContactData> s_contacts = new List<ContactData>().AsQueryable();

    [Fact]
    public void RowWithoutProtectedMembers_StoredTextInAMember_IsRefused()
    {
        Expression<Func<ContactData, PlainRow>> selector = contact => new PlainRow(contact.Id, contact.EmailProtected);
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<PlainRow>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(PlainRow)}.{nameof(PlainRow.Email)}*");
    }

    [Fact]
    public void RowWithoutProtectedMembers_StoredTextInAnInitializer_IsRefused()
    {
        Expression<Func<ContactData, PlainCard>> selector = contact => new PlainCard { Id = contact.Id, Email = contact.EmailProtected };
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<PlainCard>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(PlainCard)}.{nameof(PlainCard.Email)}*");
    }

    [Fact]
    public void RowWithoutProtectedMembers_NoStoredText_RunsAsItIs()
    {
        var query = s_contacts.Select(contact => new PlainRow(contact.Id, contact.Note));

        ProtectedProjection<PlainRow>.Of(query).Should().BeNull();
    }

    [Fact]
    public void ProtectedByteArrayMember_IsRefused()
    {
        Expression<Func<ContactData, PhotoRow>> selector = contact => new PhotoRow(contact.Id, contact.PhotoProtected);
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<PhotoRow>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(PhotoRow)}.{nameof(PhotoRow.Photo)}*byte[]*");
    }

    [Fact]
    public void ProtectedStringMember_IsResolved()
    {
        Expression<Func<ContactData, NoteRow>> selector = contact => new NoteRow(contact.Id, contact.NoteProtected);
        var query = s_contacts.Select(selector);

        ProtectedProjection<NoteRow>.Of(query).Should().NotBeNull();
    }

    [Fact]
    public void SelectOfStoredTextAlone_IsRefused()
    {
        Expression<Func<ContactData, string?>> selector = contact => contact.EmailProtected;
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<string?>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(ContactData)}.{nameof(ContactData.EmailProtected)}*");
    }

    [Fact]
    public void SelectOfConvertedStoredText_IsRefused()
    {
        Expression<Func<ContactData, object?>> selector = contact => contact.EmailProtected;
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<object?>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(ContactData)}.{nameof(ContactData.EmailProtected)}*");
    }

    [Fact]
    public void StoredTextInANestedConstruction_IsRefused()
    {
        Expression<Func<ContactData, PlainNested>> selector = contact => new PlainNested(contact.Id, new PlainInner(contact.EmailProtected));
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<PlainNested>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(PlainNested)}.{nameof(PlainNested.Inner)}*");
    }

    [Fact]
    public void StoredTextInADeeperInitializer_IsRefused()
    {
        Expression<Func<ContactData, PlainNested>> selector = contact
            => new PlainNested(contact.Id, new PlainInner(null) { Card = new PlainCard { Email = contact.EmailProtected } });
        var query = s_contacts.Select(selector);

        var act = () => ProtectedProjection<PlainNested>.Of(query);

        act.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(PlainNested)}.{nameof(PlainNested.Inner)}*");
    }

    [Fact]
    public void NestedConstructionWithoutStoredText_RunsAsItIs()
    {
        var query = s_contacts.Select(contact
            => new PlainNested(contact.Id, new PlainInner(contact.Note) { Card = new PlainCard { Id = contact.Id } }));

        ProtectedProjection<PlainNested>.Of(query).Should().BeNull();
    }

    internal sealed record PlainRow(Guid Id, string? Email);

    internal sealed record PhotoRow(Guid Id, [property: Protected] string? Photo);

    internal sealed record NoteRow(Guid Id, [property: Protected] string? Note);

    internal sealed record PlainNested(Guid Id, PlainInner Inner);

    internal sealed record PlainInner(string? Value)
    {
        public PlainCard? Card { get; init; }
    }

    internal sealed class PlainCard
    {
        public Guid Id { get; init; }

        public string? Email { get; init; }
    }
}
