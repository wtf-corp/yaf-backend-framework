using System.Collections.Concurrent;
using YAF.Http.Authentication;

namespace IntegrationTestApp.Authorization;

// The test app's API keys, in memory, by key id: the API key attack suite saves and revokes them (15 §5; 09 §3).
internal sealed class TestApiKeyStore : IApiKeyStore
{
    private readonly ConcurrentDictionary<string, StoredApiKey> _keys = new(StringComparer.Ordinal);

    public void Save(StoredApiKey stored) => _keys[stored.KeyId] = stored;

    public void Revoke(string keyId) => _keys.TryRemove(keyId, out _);

    public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct) => ValueTask.FromResult(_keys.GetValueOrDefault(keyId));
}
