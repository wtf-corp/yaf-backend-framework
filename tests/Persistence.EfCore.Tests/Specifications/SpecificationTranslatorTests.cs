using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.Tests.Conventions;
using Persistence.EfCore.Tests.Protection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Specifications;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Specifications;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Specifications;

// The translation is an expression rewrite (05 §3): it needs no store, so these tests read and compile the expression it returns. One test
// reads the SQL with ToQueryString on Npgsql over a connection string that is never opened.
public sealed class SpecificationTranslatorTests
{
    private static readonly TicketId s_owner = TicketId.New();

    [Fact]
    public void Translate_TypedMember_ComparesTheMappedProperty()
    {
        var specification = new Where(slot => slot.Owner == s_owner);

        var translated = SpecificationTranslator.Translate<ISlotMemento, SlotData>(specification);

        var comparison = translated.Body.Should().BeAssignableTo<BinaryExpression>().Subject;
        var member = comparison.Left.Should().BeAssignableTo<MemberExpression>().Subject;
        member.Member.Should().BeSameAs(typeof(SlotData).GetProperty(nameof(SlotData.Owner)));
        member.Expression.Should().BeSameAs(translated.Parameters.Single());
        translated.Compile()(new SlotData { Owner = s_owner }).Should().BeTrue();
    }

    [Fact]
    public void Translate_AndOrNot_KeepsOneParameter()
    {
        var specification = new Where(slot => slot.Owner == s_owner)
            .And(new Where(slot => slot.Capacity > 10))
            .Or(new Where(slot => slot.Capacity > 100).Not());

        var translated = SpecificationTranslator.Translate<ISlotMemento, SlotData>(specification);

        translated.Parameters.Should().ContainSingle().Which.Type.Should().Be<SlotData>();
        translated.Compile()(new SlotData { Owner = TicketId.New(), Capacity = 50 }).Should().BeTrue();
        translated.Compile()(new SlotData { Owner = TicketId.New(), Capacity = 500 }).Should().BeFalse();
    }

    [Fact]
    public void Translate_UnmappedMember_ThrowsNamingIt()
    {
        var specification = new Where(slot => slot.Booked > 0);

        var translate = () => SpecificationTranslator.Translate<ISlotMemento, SlotData>(specification);

        translate.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(ISlotMemento.Booked)}*");
    }

    [Fact]
    public void WithHasher_EqualityOnSearchable_ComparesTheHashColumnWithEveryCandidate()
    {
        var email = EmailAddress.Create("ada@example.test").Value;
        var specification = new ContactWhere(contact => contact.Email == email);

        var translated = SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());

        var contains = translated.Body.Should().BeAssignableTo<MethodCallExpression>().Subject;
        contains.Method.Name.Should().Be(nameof(Enumerable.Contains));
        var hashes = contains.Arguments[0].Should().BeAssignableTo<MemberExpression>().Subject;
        hashes.Expression.Should().BeAssignableTo<ConstantExpression>();
        Expression.Lambda<Func<string[]>>(hashes).Compile()().Should().Equal("old:ada@example.test", "new:ada@example.test");
        contains.Arguments[1].Should().BeAssignableTo<MemberExpression>().Which.Member.Should().BeSameAs(
            typeof(ContactData).GetProperty(nameof(ContactData.EmailHash)));
        var matches = translated.Compile();
        matches(new ContactData { EmailHash = "old:ada@example.test" }).Should().BeTrue();
        matches(new ContactData { EmailHash = "new:ada@example.test" }).Should().BeTrue();
        matches(new ContactData { EmailHash = "new:grace@example.test" }).Should().BeFalse();
    }

    [Fact]
    public void SearchableEquality_SendsTheHashesAsAParameter()
    {
        var email = EmailAddress.Create("ada@example.test").Value;
        var specification = new ContactWhere(contact => contact.Email == email);
        var translated = SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());
        using var provider = Provider();
        using var context = new ContactContext(
            provider.GetRequiredService<DbContextOptions<ContactContext>>(), provider.GetRequiredService<IYafDbContextServices>());

        var query = context.Set<ContactData>().Where(translated).ToQueryString();

        // ToQueryString lists the parameters' values in comment lines before the statement; the statement is what the database receives.
        var sql = string.Join('\n', query.Split('\n').Where(line => !line.StartsWith("--", StringComparison.Ordinal)));
        sql.Should().MatchRegex(@"""EmailHash"" (= ANY \(|IN \()@\w+").And.NotContain("ada@example.test");
    }

    [Fact]
    public void WithHasher_EqualityWithNull_ComparesTheHashColumnWithNull()
    {
        var specification = new ContactWhere(contact => contact.Email == null!);

        var translated = SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());

        translated.Compile()(new ContactData()).Should().BeTrue();
        translated.Compile()(new ContactData { EmailHash = "new:ada@example.test" }).Should().BeFalse();
    }

    [Fact]
    public void WithHasher_ComparedValueReadsTheParameter_ThrowsNamingTheMember()
    {
        var specification = new ContactWhere(contact => contact.Email == contact.Email);

        var translate = () => SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());

        translate.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(IContactMemento.Email)}*");
    }

    [Fact]
    public void WithoutHasher_EqualityOnSearchable_ThrowsNamingTheMemberAndTheOverload()
    {
        var email = EmailAddress.Create("ada@example.test").Value;
        var specification = new ContactWhere(contact => contact.Email == email);

        var translate = () => SpecificationTranslator.Translate<IContactMemento, ContactData>(specification);

        translate.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(IContactMemento.Email)}*{nameof(ILookupHasher)}*");
    }

    [Fact]
    public void ProtectedMemberComparedOtherwise_ThrowsNamingTheMember()
    {
        var specification = new ContactWhere(contact => contact.Email.Value.StartsWith("ada", StringComparison.Ordinal));

        var translate = () => SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());

        translate.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(IContactMemento.Email)}*");
    }

    [Fact]
    public void ProtectedNotSearchable_ThrowsNamingTheMember()
    {
        var specification = new ContactWhere(contact => contact.Note == "synthetic");

        var translate = () => SpecificationTranslator.Translate<IContactMemento, ContactData>(specification, new TwoKeyHasher());

        translate.Should().Throw<NotSupportedException>().WithMessage($"*{nameof(IContactMemento.Note)}*");
    }

    [Fact]
    public void WithoutProtectedMembers_BothOverloadsTranslateAlike()
    {
        var specification = new Where(slot => slot.Owner == s_owner)
            .And(new Where(slot => slot.Capacity > 10))
            .Or(new Where(slot => slot.Capacity > 100).Not());

        var withHasher = SpecificationTranslator.Translate<ISlotMemento, SlotData>(specification, new ThrowingHasher());
        var without = SpecificationTranslator.Translate<ISlotMemento, SlotData>(specification);

        withHasher.ToString().Should().Be(without.ToString());
        withHasher.Compile()(new SlotData { Owner = s_owner, Capacity = 50 }).Should().BeTrue();
    }

    private static ServiceProvider Provider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<ContactContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        return services.BuildServiceProvider();
    }

    private sealed class ContactContext(DbContextOptions<ContactContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ContactData>(contact =>
            {
                contact.Property(data => data.NoteProtected).HasMaxLength(100);
                contact.Property(data => data.PhotoProtected).HasMaxLength(1000);
            });
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class Where(Expression<Func<ISlotMemento, bool>> expression) : Specification<ISlotMemento>
    {
        public override Expression<Func<ISlotMemento, bool>> ToExpression() => expression;
    }

    private sealed class ContactWhere(Expression<Func<IContactMemento, bool>> expression) : Specification<IContactMemento>
    {
        public override Expression<Func<IContactMemento, bool>> ToExpression() => expression;
    }

    // A lookup ring with two keys, "old" and the current "new"; the hash is the key id and the value, so a test can read it.
    private sealed class TwoKeyHasher : ILookupHasher
    {
        public string Hash(string value) => $"new:{value}";

        public IReadOnlyList<string> Candidates(string value) => [$"old:{value}", $"new:{value}"];
    }

    // A hasher a translation without a searchable member must never ask.
    private sealed class ThrowingHasher : ILookupHasher
    {
        public string Hash(string value) => throw new InvalidOperationException("The hasher was asked for a hash.");

        public IReadOnlyList<string> Candidates(string value) => throw new InvalidOperationException("The hasher was asked for candidates.");
    }
}
