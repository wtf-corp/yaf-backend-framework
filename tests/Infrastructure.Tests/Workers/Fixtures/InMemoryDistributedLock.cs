using System.Collections.Concurrent;
using YAF.Infrastructure.Workers;

namespace Infrastructure.Tests.Workers.Fixtures;

// The lock the hosts of a test share, as a persistence package's lock behaves (05 §10): one handle holds a name, and a disposed handle
// releases only what it still holds.
internal sealed class InMemoryDistributedLock : IDistributedLock
{
    private readonly ConcurrentDictionary<string, Handle> _held = new(StringComparer.Ordinal);
    private Exception? _failNext;
    private int _attempts;
    private int _disposals;

    public int Attempts => Volatile.Read(ref _attempts);

    public int Disposals => Volatile.Read(ref _disposals);

    // Makes the next attempt throw, as one that cannot reach the database does.
    public void FailNextAttempt(Exception failure) => Volatile.Write(ref _failNext, failure);

    public ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
    {
        Interlocked.Increment(ref _attempts);
        if (Interlocked.Exchange(ref _failNext, null) is { } failure)
        {
            throw failure;
        }

        var mine = new Handle(this, name);
        return ValueTask.FromResult<IDistributedLockHandle?>(_held.GetOrAdd(name, mine) == mine ? mine : null);
    }

    // Frees the name for another before the holder learns of it, as an expired lease does.
    public Task LoseAsync(string name)
    {
        var handle = _held[name];
        _held.TryRemove(KeyValuePair.Create(name, handle));
        return handle.LoseAsync();
    }

    private sealed class Handle : IDistributedLockHandle
    {
        private readonly CancellationTokenSource _lost = new();
        private readonly InMemoryDistributedLock _owner;
        private readonly string _name;

        public Handle(InMemoryDistributedLock owner, string name) => (_owner, _name, Lost) = (owner, name, _lost.Token);

        public CancellationToken Lost { get; }

        public Task LoseAsync() => _lost.CancelAsync();

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref _owner._disposals);
            _owner._held.TryRemove(KeyValuePair.Create(_name, this));
            _lost.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
