using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Messaging;
using YAF.Core.Messaging;
using YAF.Core.Results;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// The event and the two handlers of the consumer runtime's tests (plan 0027, T21). Each handler records the context it ran in and the
// accessor of its scope.
[IntegrationEvent("conference.catalog.seat-released", 1)]
internal sealed record SeatReleasedV1(string Room) : IIntegrationEvent;

[JsonSerializable(typeof(SeatReleasedV1))]
internal sealed partial class SeatEventsContext : JsonSerializerContext;

internal sealed record HandlerRun(string Consumer, IExecutionContext Context, IExecutionContextAccessor Scope);

internal sealed class HandlerRuns
{
    private readonly ConcurrentQueue<HandlerRun> _runs = new();

    public IReadOnlyList<HandlerRun> All => [.. _runs];

    public void Add(string consumer, IExecutionContextAccessor scope) => _runs.Enqueue(new HandlerRun(consumer, scope.Current, scope));
}

// Fails on the room "fail", throws on the room "throw" and gives the message up on the room "poison".
[Consumer("tests.seat-watch")]
internal sealed class WatchSeat(HandlerRuns runs, IExecutionContextAccessor scope) : IIntegrationEventHandler<SeatReleasedV1>
{
    public ValueTask<Result> HandleAsync(SeatReleasedV1 e, MessageContext context, CancellationToken ct)
    {
        runs.Add(context.Consumer, scope);
        return e.Room switch
        {
            "fail" => ValueTask.FromResult(Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError())),
            "throw" => throw new InvalidOperationException("The test handler failed."),
            "poison" => ValueTask.FromResult(Result.Failure(MessagingErrors.Poison.ToError())),
            _ => ValueTask.FromResult(Result.Success()),
        };
    }
}

[Consumer("tests.seat-count")]
internal sealed class CountSeat(HandlerRuns runs, IExecutionContextAccessor scope) : IIntegrationEventHandler<SeatReleasedV1>
{
    public ValueTask<Result> HandleAsync(SeatReleasedV1 e, MessageContext context, CancellationToken ct)
    {
        runs.Add(context.Consumer, scope);
        return ValueTask.FromResult(Result.Success());
    }
}
