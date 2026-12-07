using System.Reflection;
using System.Reflection.Emit;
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

    // The members persistence fills (02 §5, 05 §6): the tenant, the stamps, the deletion and the erasure of the data subject's key.
    private static readonly PropertyInfo[] s_persistenceMembers =
    [
        .. typeof(ITenantOwnedMemento).GetProperties(),
        .. typeof(IStampedMemento).GetProperties(),
        .. typeof(ISoftDeletableMemento).GetProperties(),
        typeof(IDataSubjectOwnedMemento).GetProperty(nameof(IDataSubjectOwnedMemento.IsErased))!,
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

    [Fact]
    public void Unfillable_GenericType_ReadableName()
    {
        var data = new TaggedData();

        var act = () => MementoValueFiller.Fill(data, typeof(ITagged));

        act.Should().Throw<YafAssertionException>().Which.Message.Should().Contain("IList<String>").And.NotContain("`");
    }

    // A type nested in a generic type is generic, yet its name has no backtick of its own.
    [Fact]
    public void Unfillable_NestedTypeOfGenericType_ReadableName()
    {
        var data = new HeldData();

        var act = () => MementoValueFiller.Fill(data, typeof(IHeld));

        act.Should().Throw<YafAssertionException>().Which.Message.Should().Contain("'Entry'").And.Contain("Item<String>").And.NotContain("`");
    }

    // A byte has 255 values other than zero; the members after the 255th wrap around to 1 instead of overflowing.
    [Fact]
    public void Fill_ByteMembersBeyond255_Wraps()
    {
        var mementoType = ByteMemento(300);
        var memento = (IEntityMemento)Activator.CreateInstance(mementoType)!;

        MementoValueFiller.Fill(memento, mementoType);

        mementoType.GetProperties().Where(member => member.PropertyType == typeof(byte)).Select(member => member.GetValue(memento))
            .Should().HaveCount(300).And.NotContain((byte)0);
    }

    // A data class of IEntityMemento with the byte members Member1 to Member<count>, too many to declare by hand.
    private static Type ByteMemento(int count)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ByteMementos"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("ByteMementos")
            .DefineType("ByteMementoData", TypeAttributes.Public | TypeAttributes.Sealed, typeof(object), [typeof(IEntityMemento)]);
        DefineProperty(type, nameof(IEntityMemento.Id), typeof(Guid));
        for (var i = 1; i <= count; i++)
        {
            DefineProperty(type, $"Member{i}", typeof(byte));
        }

        return type.CreateType();
    }

    // An auto-property: a field, a getter and a setter.
    private static void DefineProperty(TypeBuilder type, string name, Type propertyType)
    {
        const MethodAttributes accessor = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final
            | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.SpecialName;
        var field = type.DefineField("_" + name, propertyType, FieldAttributes.Private);
        var getter = type.DefineMethod("get_" + name, accessor, propertyType, Type.EmptyTypes);
        var il = getter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
        il.Emit(OpCodes.Ret);
        var setter = type.DefineMethod("set_" + name, accessor, null, [propertyType]);
        il = setter.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, field);
        il.Emit(OpCodes.Ret);
        var property = type.DefineProperty(name, PropertyAttributes.None, propertyType, null);
        property.SetGetMethod(getter);
        property.SetSetMethod(setter);
    }

    // The names of the members whose value is still the one a new data class has.
    private static IEnumerable<string> MembersWithTheirDefault(IEnumerable<PropertyInfo> members, ShowcaseData data) =>
        members.Where(member => Equals(member.GetValue(data), member.GetValue(new ShowcaseData()))).Select(member => member.Name);

    internal interface ITagged : IEntityMemento
    {
        IList<string> Tags { get; set; }
    }

    private sealed class TaggedData : ITagged
    {
        public Guid Id { get; set; }

        public IList<string> Tags { get; set; } = [];
    }

    internal interface IHeld : IEntityMemento
    {
        Holder<string>.Item? Entry { get; set; }
    }

    private sealed class HeldData : IHeld
    {
        public Guid Id { get; set; }

        public Holder<string>.Item? Entry { get; set; } = new();
    }

    internal static class Holder<T>
    {
        internal sealed class Item;
    }
}
