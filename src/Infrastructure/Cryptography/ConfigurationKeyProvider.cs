using Microsoft.Extensions.Options;
using YAF.Application.Security.Protection;

namespace YAF.Infrastructure.Cryptography;

// The key provider `configuration` (10 §1 rule 7, §2 row Encryption): the rings of Encryption:Keys:<purpose>:<id> and the current ids of
// Encryption:Current:<purpose>, as the configuration and its secret stores give them. EncryptionOptionsValidation has checked that every
// key is base64 and every id well formed before the host starts.
internal sealed class ConfigurationKeyProvider(IOptions<EncryptionOptions> options) : IKeyProvider
{
    public const string Key = "configuration";

    public ValueTask<KeyRingContent> GetAsync(string purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        if (!KeyPurposes.All.Contains(purpose, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{purpose}' is not a key purpose; use one of KeyPurposes.All.", nameof(purpose));
        }

        var settings = options.Value;
        settings.Current.TryGetValue(purpose, out var current);
        IReadOnlyList<RingKey> keys = settings.Keys.TryGetValue(purpose, out var ring)
            ? [.. ring.Select(entry => new RingKey(entry.Key, Convert.FromBase64String(entry.Value)))]
            : [];
        return ValueTask.FromResult(new KeyRingContent(current, keys));
    }
}
