using System.Reflection;
using YAF.Analyzers.Mementos;
using YAF.Analyzers.TypedIds;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore;

namespace Analyzers.Tests.Mementos;

public sealed class MementoDataGeneratorTests
{
    private const string Usings = """
        using System;
        using YAF.Core.Classification;
        using YAF.Core.Ids;
        using YAF.Domain;
        using YAF.Domain.Mementos;
        using YAF.Domain.ValueObjects;
        using YAF.Persistence.EfCore;

        namespace Probe;

        """;

    // A typed id, an enum and a smart enumeration as the domain declares them (02 §3, §6.2).
    private const string DomainTypes = """
        [TypedId]
        public readonly partial record struct TrackId;

        public enum SessionStatus { Draft, Published }

        public sealed record SessionFormat : Enumeration<SessionFormat>
        {
            public static readonly SessionFormat Talk = new("talk", "Talk");

            private SessionFormat(string code, string name) : base(code, name) { }
        }

        """;

    [Fact]
    public async Task AggregateMemento_DerivesFromAggregateDataAndEmitsItsMembers()
    {
        const string source = """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento, ISoftDeletableMemento
                {
                    string Title { get; set; }
                    int Capacity { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Type(result, "Probe.SessionData");
        data.BaseType.Should().Be<AggregateData>();
        Declared(data).Keys.Should().BeEquivalentTo("Title", "Capacity", "DeletedAt", "DeletedBy");
        Declared(data).Values.Should().OnlyContain(property => property.CanWrite && property.SetMethod!.IsPublic);
    }

    [Fact]
    public async Task OwnedEntityMemento_DerivesFromOwnedEntityData()
    {
        const string source = """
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

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Type(result, "Probe.SeatData");
        data.BaseType.Should().Be<OwnedEntityData>();
        Declared(data).Keys.Should().BeEquivalentTo("Row");
    }

    [Fact]
    public async Task EntityMemento_DerivesFromNothingAndEmitsEveryMember()
    {
        const string source = """
            public partial class Tag
            {
                public interface IMemento : IEntityMemento, IDataSubjectOwnedMemento
                {
                    string Label { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class TagData : Tag.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Type(result, "Probe.TagData");
        data.BaseType.Should().Be<object>();
        Declared(data).Keys.Should().BeEquivalentTo("Id", "DataSubjectId", "IsErased", "Label");
    }

    [Fact]
    public async Task TypedMembers_KeepTheirTypes()
    {
        const string source = DomainTypes + """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    TrackId TrackId { get; set; }
                    SessionStatus Status { get; set; }
                    SessionFormat Format { get; set; }
                    Money Price { get; set; }
                    [StoredInClear("a plain column, so that the type is kept; the protected shape is ProtectedStorageGeneratorTests'")]
                    EmailAddress Contact { get; set; }
                    DateTimeOffset StartsAt { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Declared(Type(result, "Probe.SessionData")).ToDictionary(pair => pair.Key, pair => pair.Value.PropertyType).Should().BeEquivalentTo(
            new Dictionary<string, Type>
            {
                ["TrackId"] = Type(result, "Probe.TrackId"),
                ["Status"] = Type(result, "Probe.SessionStatus"),
                ["Format"] = Type(result, "Probe.SessionFormat"),
                ["Price"] = typeof(Money),
                ["Contact"] = typeof(EmailAddress),
                ["StartsAt"] = typeof(DateTimeOffset),
            });
    }

    [Fact]
    public async Task NullableMembers_StayNullable()
    {
        const string source = DomainTypes + """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    string Title { get; set; }
                    string? Subtitle { get; set; }
                    int? Limit { get; set; }
                    TrackId? TrackId { get; set; }
                    SessionFormat? Format { get; set; }
                    Money? Fee { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var nullability = new NullabilityInfoContext();
        Declared(Type(result, "Probe.SessionData")).ToDictionary(pair => pair.Key, pair => nullability.Create(pair.Value).ReadState).Should().BeEquivalentTo(
            new Dictionary<string, NullabilityState>
            {
                ["Title"] = NullabilityState.NotNull,
                ["Subtitle"] = NullabilityState.Nullable,
                ["Limit"] = NullabilityState.Nullable,
                ["TrackId"] = NullabilityState.Nullable,
                ["Format"] = NullabilityState.Nullable,
                ["Fee"] = NullabilityState.Nullable,
            });
    }

    [Fact]
    public async Task MemberInOtherPartialPart_IsNotEmitted()
    {
        const string source = """
            public partial class Session
            {
                public interface IMemento : IAggregateMemento
                {
                    string Title { get; set; }
                    int Capacity { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class SessionData : Session.IMemento;

            internal sealed partial class SessionData
            {
                public string Title { get; set; } = "untitled";
            }
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Type(result, "Probe.SessionData");
        Declared(data).Keys.Should().BeEquivalentTo("Title", "Capacity");
        Declared(data)["Title"].GetValue(Activator.CreateInstance(data)).Should().Be("untitled");
    }

    // The typed id generator runs too, so that a typed id of the snippet is a complete id, as in a domain project.
    private static Task<HarnessResult> RunAsync(string source) =>
        GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator(), new TypedIdGenerator()]);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    // The public properties the data class declares itself, generated or hand-written; inherited ones are the base class's.
    private static Dictionary<string, PropertyInfo> Declared(Type data) =>
        data.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ToDictionary(property => property.Name);
}
