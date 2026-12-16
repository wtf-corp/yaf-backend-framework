using System.Text.Json.Serialization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Messaging;
using YAF.Application.Processes;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace Infrastructure.Tests.Processes.Fixtures;

internal sealed record OrderPlaced(string Order);

internal sealed record OrderPaid(string Order, bool Refused = false);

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

// What is read back through a setter or a constructor, and a computed member that is not written.
internal sealed class RestorableState : ProcessState
{
    public List<Seat> Seats { get; set; } = [new(1)];

    [JsonIgnore]
    public bool IsFull => Seats.Count > 1;

    internal sealed record Seat(int Number);
}
