using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.Events;
using YAF.Domain;

namespace Infrastructure.Tests.Processes.Fixtures;

internal sealed record OrderPlaced(string Order) : DomainEvent;

internal sealed record OrderPaid(string Order, bool Refused = false) : DomainEvent;

// The process manager of the router's tests: it keeps the messages it handled and the tenant it ran in, in a field and a property, as the
// examples of 04 §9 and of ProcessManager<TState> write their state.
internal sealed class OrderProcess(IExecutionContextAccessor accessor)
    : ProcessManager<OrderProcess.State>, IStartedBy<OrderPlaced>, IHandles<OrderPaid>
{
    public ValueTask<Result> HandleAsync(OrderPlaced message, IProcessContext context, CancellationToken ct) => Handled("placed", refused: false);

    public ValueTask<Result> HandleAsync(OrderPaid message, IProcessContext context, CancellationToken ct) => Handled("paid", message.Refused);

    protected override void Correlate(ICorrelationBuilder c) => c.On<OrderPlaced>(e => e.Order).On<OrderPaid>(e => e.Order);

    private ValueTask<Result> Handled(string step, bool refused)
    {
        Data.Steps.Add(step);
        Data.Tenant = accessor.Current.TenantId;
        return ValueTask.FromResult(refused ? Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()) : Result.Success());
    }

    internal sealed class State : ProcessState
    {
        public List<string> Steps = [];

        public TenantId? Tenant { get; set; }
    }
}

[Consumer("tests.named-tickets")]
internal sealed class NamedTicketProcess : ProcessManager<NamedTicketProcess.State>, IStartedBy<TicketIssuedV1>
{
    public ValueTask<Result> HandleAsync(TicketIssuedV1 message, IProcessContext context, CancellationToken ct) => ValueTask.FromResult(Result.Success());

    protected override void Correlate(ICorrelationBuilder c) => c.On<TicketIssuedV1>(e => e.Ticket);

    internal sealed class State : ProcessState;
}

// Abstract, so that the generated registry of this assembly does not list it: the tests of the start check do, with a state or a name.
internal abstract class ListedProcess<TState> : ProcessManager<TState>
    where TState : ProcessState, new();

internal sealed class PersonalState : ProcessState
{
    [PersonalData(PersonalDataCategory.Contact)]
    public string Email { get; set; } = "";
}

internal sealed class NestedState : ProcessState
{
    public List<Door> Doors { get; } = [new("")];

    internal sealed record Door([property: SecretData] string Code);
}

// Members that are written and cannot be read back: a get-only collection, a computed member, and below them a private setter and a readonly field.
internal sealed class LossyState : ProcessState
{
    public readonly int Opened = 1;

    public List<Guid> Seats { get; } = [];

    public bool IsFull => Seats.Count > 1;

    public Dictionary<string, Row?> Rows { get; set; } = new() { ["a"] = new Row() };

    internal record struct Row
    {
        public int Number { get; private set; }
    }
}

// What is read back through a setter or a constructor, the converters of typed ids, enums and Enumeration, and a computed member not written.
internal sealed class RestorableState : ProcessState
{
    public List<Seat> Seats { get; set; } = [new(1)];

    public SeatId? Last { get; set; }

    public Zone Area { get; set; } = Zone.Hall;

    public Dictionary<Level, DateTimeOffset?> Closed { get; set; } = [];

    [JsonIgnore]
    public bool IsFull => Seats.Count > 1;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    internal enum Level
    {
        Ground,
    }

    internal sealed class Seat(int number)
    {
        public int Number { get; } = number;
    }

    [JsonConverter(typeof(EnumerationJsonConverterFactory))]
    internal sealed record Zone : Enumeration<Zone>
    {
        public static readonly Zone Hall = new("hall", "Hall");

        private Zone(string code, string name)
            : base(code, name)
        {
        }
    }
}

[TypedId]
internal readonly partial record struct SeatId;

// A member of every kind whose stored content its declaration does not show, so that the classification check cannot see it.
[JsonDerivedType(typeof(DerivedState), "derived")]
internal class OpenState : ProcessState
{
    public Step Current { get; set; } = new AskGuest("");

    public List<object> Anything { get; set; } = [];

    public IStep? Contract { get; set; }

    public JsonElement Raw { get; set; }

    public JsonObject? Node { get; set; }

    public Converted? ByType { get; set; } = new();

    [JsonConverter(typeof(AnyConverter<int>))]
    public int? ByMember { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Rest { get; set; }

    internal sealed class DerivedState : OpenState;

    internal interface IStep
    {
        string Name { get; set; }
    }

    [JsonDerivedType(typeof(AskGuest), "ask")]
    internal record Step;

    internal sealed record AskGuest([property: PersonalData(PersonalDataCategory.Contact)] string Email) : Step;

    [JsonConverter(typeof(AnyConverter<Converted>))]
    internal sealed record Converted;

    internal sealed class AnyConverter<T> : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw new NotSupportedException();
    }
}
