using System.Globalization;
using Microsoft.CodeAnalysis;
using YAF.Analyzers.Mementos;

namespace Analyzers.Tests.Mementos;

public sealed class MementoDataDiagnosticTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using YAF.Domain.Mementos;
        using YAF.Persistence.EfCore;

        namespace Probe;

        """;

    // A child entity's memento, with no data class of its own.
    private const string Seat = """
        public partial class Seat
        {
            public interface IMemento : IOwnedEntityMemento
            {
                int Row { get; set; }
            }
        }

        """;

    [Fact]
    public async Task NotPartial_ReportsYAF2010()
    {
        const string source = """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento { }
            }

            [MementoData]
            internal sealed class SessionData : AggregateData, Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal("YAF2010 Error SessionData: The memento data class 'Probe.SessionData' is not partial");
    }

    [Fact]
    public async Task NoMementoInterface_ReportsYAF2010()
    {
        const string source = """
            [MementoData]
            internal sealed partial class SessionData;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal(
            "YAF2010 Error SessionData: The memento data class 'Probe.SessionData' implements no memento interface");
    }

    [Fact]
    public async Task TwoMementoInterfaces_ReportsYAF2010()
    {
        const string source = """
            public partial class Tag
            {
                public interface IMemento : IEntityMemento { }
            }

            public partial class Label
            {
                public interface IMemento : IEntityMemento { }
            }

            [MementoData]
            internal sealed partial class TagData : Tag.IMemento, Label.IMemento
            {
                public Guid Id { get; set; }
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Select(Describe).Should().Equal("YAF2010 Error TagData: The memento data class 'Probe.TagData' "
            + "implements more than one memento interface: 'Probe.Label.IMemento', 'Probe.Tag.IMemento'");
    }

    [Fact]
    public async Task ChildWithoutDataClass_ReportsYAF2010()
    {
        const string source = Seat + """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    IList<Seat.IMemento> Seats { get; }
                    Seat.IMemento NewSeat();
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        // The compiler also reports the two members the generator could not emit; YAF2010 names the cause, once for the child.
        result.Diagnostics.Where(diagnostic => diagnostic.Id == "YAF2010").Select(Describe).Should().Equal("YAF2010 Error SessionData: "
            + "The memento data class 'Probe.SessionData' needs a [MementoData] class for the child memento interface 'Probe.Seat.IMemento'");
    }

    [Fact]
    public async Task ChildFactoryWithoutDataClass_ReportsYAF2010()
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

        result.Diagnostics.Where(diagnostic => diagnostic.Id == "YAF2010").Select(Text).Should().Equal("SessionData");
    }

    [Fact]
    public async Task ChildMemberInOtherPartialPart_ReportsNothing()
    {
        const string source = Seat + """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    IList<Seat.IMemento> Seats { get; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;

            internal sealed partial class SessionData
            {
                public IList<Seat.IMemento> Seats { get; } = new List<Seat.IMemento>();
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidDeclaration_ReportsNothing()
    {
        const string source = Seat + """
            [MementoData]
            internal sealed partial class SeatData : Seat.IMemento;

            public partial class Session
            {
                public interface IMemento : IAggregateMemento, ISoftDeletableMemento
                {
                    string Title { get; set; }
                    IList<Seat.IMemento> Seats { get; }
                    Seat.IMemento NewSeat();
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
    }

    // The generator runs too, so that the analyzer sees the members it emitted, as in a build.
    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator()], [new MementoDataAnalyzer()]);

    private static string Describe(Diagnostic diagnostic) =>
        $"{diagnostic.Id} {diagnostic.Severity} {Text(diagnostic)}: {diagnostic.GetMessage(CultureInfo.InvariantCulture)}";

    private static string Text(Diagnostic diagnostic) =>
        diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);
}
