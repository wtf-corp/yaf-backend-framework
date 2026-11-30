using System.Collections;
using System.Reflection;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

public sealed class MementoDataChildTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using YAF.Domain.Mementos;
        using YAF.Persistence.EfCore;

        namespace Probe;

        """;

    // A child entity with its memento and data class, as a child of an aggregate declares them (02 §5).
    private const string Seat = """
        public partial class Seat
        {
            public interface IMemento : IOwnedEntityMemento
            {
                int Row { get; set; }
            }
        }

        [MementoData]
        internal sealed partial class SeatData : Seat.IMemento;

        """;

    // An aggregate with one collection of seats.
    private const string SessionWithSeats = """
        public partial class Session
        {
            public interface IMemento : IAggregateMemento
            {
                IList<Seat.IMemento> Seats { get; }
            }
        }

        [MementoData]
        internal sealed partial class SessionData : Session.IMemento;
        """;

    [Fact]
    public async Task ChildCollection_EmitsRowsAndInterfaceView()
    {
        using var result = await RunAsync(Seat + SessionWithSeats);

        result.Diagnostics.Should().BeEmpty();
        var data = Type(result, "Probe.SessionData");
        Declared(data).Keys.Should().BeEquivalentTo("SeatRows");
        Declared(data)["SeatRows"].PropertyType.Should().Be(typeof(List<>).MakeGenericType(Type(result, "Probe.SeatData")));
        Declared(data)["SeatRows"].CanWrite.Should().BeFalse();
        var instance = Activator.CreateInstance(data)!;
        Rows(data, instance, "SeatRows").Cast<object>().Should().BeEmpty();
        View(result, instance, "Seats").Should().NotBeSameAs(Rows(data, instance, "SeatRows"));
    }

    [Fact]
    public async Task NewChild_ReturnsTheChildsDataClass()
    {
        const string source = Seat + """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    Seat.IMemento NewSeat();
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var instance = Activator.CreateInstance(Type(result, "Probe.SessionData"))!;
        Type(result, "Probe.Session+IMemento").GetMethod("NewSeat")!.Invoke(instance, null).Should().BeOfType(Type(result, "Probe.SeatData"));
    }

    [Fact]
    public async Task TwoCollectionsOfOneChild_UseMemberNames()
    {
        const string source = Seat + """
            public partial class Tag
            {
                public interface IMemento : IOwnedEntityMemento
                {
                    string Label { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class TagData : Tag.IMemento;

            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    IList<Seat.IMemento> Seats { get; }
                    IList<Seat.IMemento> ReservedSeats { get; }
                    IList<Tag.IMemento> Tags { get; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Declared(Type(result, "Probe.SessionData")).Keys.Should().BeEquivalentTo("SeatsRows", "ReservedSeatsRows", "TagRows");
    }

    [Fact]
    public async Task View_AddsToRows()
    {
        using var result = await RunAsync(Seat + SessionWithSeats);
        var data = Type(result, "Probe.SessionData");
        var instance = Activator.CreateInstance(data)!;
        var seat = Activator.CreateInstance(Type(result, "Probe.SeatData"))!;

        Collection(result).GetMethod("Add")!.Invoke(View(result, instance, "Seats"), [seat]);

        Rows(data, instance, "SeatRows").Cast<object>().Should().ContainSingle().Which.Should().BeSameAs(seat);
    }

    [Fact]
    public async Task View_RemovesFromRows()
    {
        using var result = await RunAsync(Seat + SessionWithSeats);
        var data = Type(result, "Probe.SessionData");
        var instance = Activator.CreateInstance(data)!;
        var seat = Activator.CreateInstance(Type(result, "Probe.SeatData"))!;
        Rows(data, instance, "SeatRows").Add(seat);

        var removed = Collection(result).GetMethod("Remove")!.Invoke(View(result, instance, "Seats"), [seat]);

        removed.Should().Be(true);
        Rows(data, instance, "SeatRows").Cast<object>().Should().BeEmpty();
    }

    [Fact]
    public async Task View_ItemOfAnotherType_ThrowsInvalidCast()
    {
        const string other = """

            internal sealed class OtherSeat : Seat.IMemento
            {
                public System.Guid Id { get; set; }
                public System.DateTimeOffset CreatedAt { get; set; }
                public System.Guid CreatedBy { get; set; }
                public System.DateTimeOffset ModifiedAt { get; set; }
                public System.Guid ModifiedBy { get; set; }
                public int Row { get; set; }
            }
            """;
        using var result = await RunAsync(Seat + SessionWithSeats + other);
        var instance = Activator.CreateInstance(Type(result, "Probe.SessionData"))!;
        var seat = Activator.CreateInstance(Type(result, "Probe.OtherSeat"))!;

        var add = () => Collection(result).GetMethod("Add")!.Invoke(View(result, instance, "Seats"), [seat]);

        add.Should().Throw<TargetInvocationException>().WithInnerException<InvalidCastException>();
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator()]);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    // The public properties the data class declares itself; inherited ones are the base class's, the interface's view is explicit.
    private static Dictionary<string, PropertyInfo> Declared(Type data) =>
        data.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ToDictionary(property => property.Name);

    // The mapped rows, as the non-generic list that List<T> also is.
    private static IList Rows(Type data, object instance, string name) => (IList)data.GetProperty(name)!.GetValue(instance)!;

    // The collection as the domain sees it, through the memento interface.
    private static object View(HarnessResult result, object instance, string name) =>
        Type(result, "Probe.Session+IMemento").GetProperty(name)!.GetValue(instance)!;

    private static Type Collection(HarnessResult result) => typeof(ICollection<>).MakeGenericType(Type(result, "Probe.Seat+IMemento"));
}
