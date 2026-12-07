using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using YAF.Core.Ids;
using YAF.Infrastructure.Cryptography;

namespace YAF.Persistence.EfCore.Protection;

// 05 §6 (Per-subject keys); plan 0023, T25 and Q1. The unwrapped data keys of this instance, per context, tenant and subject, for
// Encryption:SubjectKeyCacheSeconds after they were added, with the time from TimeProvider. The cache owns the bytes it is given and hands out
// copies, so an entry's bytes can be zeroed when it leaves the cache, by expiry, by eviction or when the container is disposed, while a
// caller still uses its copy. Expired entries are swept at most once per window. A singleton that takes no scoped service: the key ring and
// the context stay with the scoped SubjectKeyStore.
internal sealed class SubjectKeyCache<TContext>(IOptions<EncryptionOptions> options, TimeProvider timeProvider) : IDisposable
    where TContext : YafDbContext
{
    private readonly TimeSpan _window = TimeSpan.FromSeconds(options.Value.SubjectKeyCacheSeconds);
    private readonly Dictionary<(Guid Tenant, Guid Subject), Entry> _entries = [];
    private readonly Lock _lock = new();
    private DateTimeOffset _nextSweep = DateTimeOffset.MinValue;

    // Gets a copy of the subject's key when an entry for it has not expired.
    public bool TryGet(TenantId tenant, DataSubjectId subject, [NotNullWhen(true)] out SubjectKey? key)
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            Sweep(now);
            if (_entries.TryGetValue((tenant.Value, subject.Value), out var entry) && entry.Expires > now)
            {
                key = new SubjectKey(entry.Key.Id, (byte[])entry.Key.Key.Clone());
                return true;
            }

            Remove((tenant.Value, subject.Value));
            key = null;
            return false;
        }
    }

    // Adds the subject's key, whose bytes the cache owns from now on, and zeroes those of an entry it replaces.
    public void Add(TenantId tenant, DataSubjectId subject, SubjectKey key)
    {
        lock (_lock)
        {
            var now = timeProvider.GetUtcNow();
            Sweep(now);
            Remove((tenant.Value, subject.Value));
            _entries[(tenant.Value, subject.Value)] = new Entry(key, now + _window);
        }
    }

    // Removes the subject's entry, if there is one, and zeroes its bytes.
    public void Evict(TenantId tenant, DataSubjectId subject)
    {
        lock (_lock)
        {
            Remove((tenant.Value, subject.Value));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var entry in _entries.Values)
            {
                CryptographicOperations.ZeroMemory(entry.Key.Key);
            }

            _entries.Clear();
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        if (now < _nextSweep)
        {
            return;
        }

        foreach (var expired in _entries.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToList())
        {
            Remove(expired);
        }

        _nextSweep = now + _window;
    }

    private void Remove((Guid Tenant, Guid Subject) id)
    {
        if (_entries.Remove(id, out var entry))
        {
            CryptographicOperations.ZeroMemory(entry.Key.Key);
        }
    }

    private sealed record Entry(SubjectKey Key, DateTimeOffset Expires);
}
