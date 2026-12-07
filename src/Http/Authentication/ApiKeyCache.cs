using System.Collections.Concurrent;

namespace YAF.Http.Authentication;

/// <summary>
/// Caches the stored API keys the <see cref="IApiKeyStore"/> found, by key id, for at most 60 seconds and never past a key's expiry
/// (<c>09</c> §3). It holds what the store returned (salt, hash, pepper key id, expiry, owner), never a presented key or its secret, and
/// caches no miss. A key revoked in the store is refused once its entry expires.
/// </summary>
/// <remarks>A singleton: the store is passed on each lookup, since the app may register it scoped.</remarks>
internal sealed class ApiKeyCache(TimeProvider timeProvider)
{
    private static readonly TimeSpan s_lifetime = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Returns the cached stored key with the id <paramref name="keyId"/>, or asks <paramref name="store"/> and caches what it finds.</summary>
    /// <param name="keyId">The key id, as <see cref="ApiKeys.TryParse"/> gave it.</param>
    /// <param name="store">The store to ask when no entry is current.</param>
    /// <param name="ct">Cancels the lookup.</param>
    /// <returns>The stored key; <see langword="null"/> when the store has none with that id.</returns>
    public async ValueTask<StoredApiKey?> FindAsync(string keyId, IApiKeyStore store, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        if (_entries.TryGetValue(keyId, out var entry))
        {
            if (entry.Until > now)
            {
                return entry.Stored;
            }

            _entries.TryRemove(new KeyValuePair<string, Entry>(keyId, entry));
        }

        var stored = await store.FindAsync(keyId, ct).ConfigureAwait(false);
        if (stored is not null)
        {
            var until = now + s_lifetime < stored.ExpiresAt ? now + s_lifetime : stored.ExpiresAt;
            if (until > now)
            {
                _entries[keyId] = new Entry(stored, until);
            }
        }

        return stored;
    }

    private sealed record Entry(StoredApiKey Stored, DateTimeOffset Until);
}
