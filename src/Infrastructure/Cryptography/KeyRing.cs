using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Cryptography;

// 05 §6 (Keys); 09 §6, §8; ADR-0011; plan 0023, T12 and Q8. One ring per purpose, read from the IKeyProvider on first use; in Development a
// ring the startup check gave a random key (KeyRingStartupCheck.EphemeralRing) uses that key instead. New values are protected under the
// current key, any key of the ring unprotects and verifies. An unknown key id throws and records crypto.key_missing, a value that does not
// open throws and records crypto.decrypt_failed; the stored text is never returned and no message holds a value or a key. Each operation is
// counted on yaf.crypto.operations{purpose}. Key material never leaves this class. It is scoped, as the security event recorder is, so an
// event carries the caller's execution context; the rings and the counter belong to the process (Rings, a singleton).
internal sealed class KeyRing(KeyRing.Rings rings, ICryptoSuite suite, ISecurityEventRecorder recorder) : IKeyRing
{
    public string CurrentKeyId(string purpose) => rings.Get(purpose).Current(purpose).Id;

    public IReadOnlyList<string> KeyIds(string purpose) => rings.Get(purpose).Ids;

    public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        var current = rings.Get(purpose).Current(purpose);
        var value = suite.Seal(current.Material.Span, current.Id, plaintext, associatedData);
        rings.Count(purpose);
        return value;
    }

    public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData)
    {
        ArgumentNullException.ThrowIfNull(value);
        var ring = rings.Get(purpose);
        string keyId;
        try
        {
            keyId = suite.KeyIdOf(value);
        }
        catch (CryptographicException)
        {
            Record(SecurityEventTypes.CryptoDecryptFailed, SecurityEventSeverity.Critical, purpose, "The value is not in a known format.");
            throw;
        }

        var key = Key(ring, purpose, keyId);
        byte[] plaintext;
        try
        {
            plaintext = suite.Open(key.Span, value, associatedData);
        }
        catch (CryptographicException)
        {
            Record(SecurityEventTypes.CryptoDecryptFailed, SecurityEventSeverity.Critical, purpose, $"The value under key {keyId} did not authenticate.");
            throw;
        }

        rings.Count(purpose);
        return plaintext;
    }

    public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        var mac = HMACSHA256.HashData(Key(rings.Get(purpose), purpose, keyId).Span, data);
        rings.Count(purpose);
        return mac;
    }

    private ReadOnlyMemory<byte> Key(Ring ring, string purpose, string keyId)
    {
        if (ring.Keys.TryGetValue(keyId, out var key))
        {
            return key;
        }

        Record(SecurityEventTypes.CryptoKeyMissing, SecurityEventSeverity.Warning, purpose, $"The key {keyId} is not in the ring.");
        throw new CryptographicException($"The key {keyId} is not in the ring {purpose}: add it to Encryption:Keys:{purpose}, or re-encrypt the values it protects.");
    }

    private void Record(string type, SecurityEventSeverity severity, string purpose, string reason) => recorder.Record(new SecurityEvent
    {
        Type = type,
        Severity = severity,
        Outcome = SecurityEventOutcome.Failure,
        Resource = purpose,
        Reason = reason,
    });

    // The rings and the counter of the process.
    internal sealed class Rings
    {
        private static readonly string? s_version = typeof(KeyRing).Assembly.GetName().Version?.ToString();

        private readonly IKeyProvider _provider;
        private readonly KeyRingStartupCheck _startupCheck;
        private readonly Counter<long> _operations;
        private readonly ConcurrentDictionary<string, Ring> _rings = new(StringComparer.Ordinal);

        public Rings(IKeyProvider provider, KeyRingStartupCheck startupCheck, IMeterFactory meterFactory)
        {
            _provider = provider;
            _startupCheck = startupCheck;
            var meter = meterFactory.Create(
                new MeterOptions(TelemetryCatalog.InfrastructureSource) { Version = s_version, TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl });
            _operations = meter.CreateCounter<long>(TelemetryCatalog.CryptoOperationsMetric, description: "Key ring operations by purpose.");
        }

        public Ring Get(string purpose)
        {
            ArgumentNullException.ThrowIfNull(purpose);
            if (!KeyPurposes.All.Contains(purpose, StringComparer.Ordinal))
            {
                throw new ArgumentException($"'{purpose}' is not a key purpose; use one of KeyPurposes.All.", nameof(purpose));
            }

            if (_rings.TryGetValue(purpose, out var cached))
            {
                return cached;
            }

            var ring = new Ring(_startupCheck.EphemeralRing(purpose) ?? Read(purpose));

            // A ring without a usable current key is read again on its next use, in case the startup check has not run yet.
            return ring.HasCurrent ? _rings.GetOrAdd(purpose, ring) : ring;
        }

        public void Count(string purpose) => _operations.Add(1, new KeyValuePair<string, object?>("purpose", purpose));

        // The configuration provider completes at once; a provider that does not is waited for once per purpose and process.
        private KeyRingContent Read(string purpose)
        {
            var read = _provider.GetAsync(purpose, CancellationToken.None);
            return read.IsCompletedSuccessfully ? read.Result : read.AsTask().GetAwaiter().GetResult();
        }
    }

    internal sealed class Ring(KeyRingContent content)
    {
        public Dictionary<string, ReadOnlyMemory<byte>> Keys { get; } =
            content.Keys.DistinctBy(key => key.Id, StringComparer.Ordinal).ToDictionary(key => key.Id, key => key.Material, StringComparer.Ordinal);

        public IReadOnlyList<string> Ids => [.. Keys.Keys];

        public bool HasCurrent => content.CurrentKeyId is { } id && Keys.ContainsKey(id);

        public (string Id, ReadOnlyMemory<byte> Material) Current(string purpose) => HasCurrent
            ? (content.CurrentKeyId!, Keys[content.CurrentKeyId!])
            : throw new InvalidOperationException(
                $"The ring {purpose} has no current key: set Encryption:Current:{purpose} to the id of a 256-bit key of Encryption:Keys:{purpose}.");
    }
}
