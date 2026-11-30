using System.Linq.Expressions;
using Persistence.EfCore.Tests.Conventions;
using YAF.Domain.Specifications;
using YAF.Persistence.EfCore.Specifications;

namespace Persistence.EfCore.Tests.Specifications;

// The translation is an expression rewrite (05 §3): it needs no store, so these tests read and compile the expression it returns.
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

    private sealed class Where(Expression<Func<ISlotMemento, bool>> expression) : Specification<ISlotMemento>
    {
        public override Expression<Func<ISlotMemento, bool>> ToExpression() => expression;
    }
}
