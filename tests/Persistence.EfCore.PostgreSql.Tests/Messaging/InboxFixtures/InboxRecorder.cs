using System.Collections.Concurrent;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// What the consumers of InboxHost did, also in a transaction that rolled back: each run, with the course of its event, the consumer and the
// execution context it ran in, recorded as it starts; and the result of each request the store handler sent.
internal sealed class InboxRecorder
{
    private readonly ConcurrentQueue<Run> _runs = new();
    private readonly ConcurrentQueue<(Guid Course, Result Result)> _sent = new();

    public void Started(Guid course, string consumer, IExecutionContext context) =>
        _runs.Enqueue(new Run(course, consumer, context.TenantId, context.Actor, context.Initiator));

    public void Sent(Guid course, Result result) => _sent.Enqueue((course, result));

    // The runs of the consumer on the event of the course, in order.
    public IReadOnlyList<Run> Of(Guid course, string consumer) => [.. _runs.Where(run => run.Course == course && run.Consumer == consumer)];

    // The results of the requests sent for the course, in order.
    public IReadOnlyList<Result> SentFor(Guid course) => [.. _sent.Where(sent => sent.Course == course).Select(sent => sent.Result)];

    internal sealed record Run(Guid Course, string Consumer, TenantId? Tenant, Principal Actor, PrincipalRef? Initiator);
}
