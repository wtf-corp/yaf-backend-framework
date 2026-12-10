using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// The inbox of the consumer runtime's tests (plan 0027, T22). As a unit of work over the host's FakeUnitOfWork, it commits the records made
// in the work when the work succeeds and drops them when it fails or throws, as the handler's transaction would; a record outside a unit of
// work throws, as the store's contract says. Each dead letter is kept with the scope it was written in.
internal sealed class InMemoryInboxStore(FakeUnitOfWork inner) : IInboxStore, IUnitOfWork
{
    private readonly ConcurrentDictionary<(string Consumer, MessageId MessageId), bool> _handled = new();
    private readonly AsyncLocal<List<(string Consumer, MessageId MessageId)>?> _pending = new();
    private readonly ConcurrentQueue<StoredDeadLetter> _deadLetters = new();
    private int _writing;
    private int _mostWritesAtOnce;

    public IReadOnlyCollection<(string Consumer, MessageId MessageId)> Handled => [.. _handled.Keys];

    public IReadOnlyList<StoredDeadLetter> DeadLetters => [.. _deadLetters];

    public int MostWritesAtOnce => Volatile.Read(ref _mostWritesAtOnce);

    public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
        where TResult : IResult
    {
        var pending = new List<(string Consumer, MessageId MessageId)>();
        _pending.Value = pending;
        var result = await inner.ExecuteAsync(work, ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            foreach (var record in pending)
            {
                _handled.TryAdd(record, true);
            }
        }

        return result;
    }

    public ValueTask<bool> TryRecordAsync(string consumer, MessageId messageId, CancellationToken ct)
    {
        var pending = _pending.Value ?? throw new InvalidOperationException("No unit of work is active in the caller's scope.");
        if (_handled.ContainsKey((consumer, messageId)) || pending.Contains((consumer, messageId)))
        {
            return ValueTask.FromResult(false);
        }

        pending.Add((consumer, messageId));
        return ValueTask.FromResult(true);
    }

    // The dead-letter store of one DI scope.
    public IDeadLetterStore DeadLettersOf(IServiceProvider scope) => new Writer(this, scope);

    private sealed class Writer(InMemoryInboxStore store, IServiceProvider scope) : IDeadLetterStore
    {
        public async ValueTask AddAsync(DeadLetteredMessage message, CancellationToken ct)
        {
            var tenants = scope.GetRequiredService<ITenantScope>();
            var actor = scope.GetRequiredService<IExecutionContextAccessor>().Current.Actor;
            var writing = Interlocked.Increment(ref store._writing);
            InterlockedMax(ref store._mostWritesAtOnce, writing);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20), ct).ConfigureAwait(false);
                store._deadLetters.Enqueue(new StoredDeadLetter(message, tenants.TenantId, tenants.IsCrossTenant, actor));
            }
            finally
            {
                Interlocked.Decrement(ref store._writing);
            }
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }
}

internal sealed record StoredDeadLetter(DeadLetteredMessage Message, TenantId? ScopeTenant, bool CrossTenant, Principal Actor);
