using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Cryptography;

// 05 §6 (Keys); 09 §1 S3, §6; ADR-0011; plan 0023, T11. Each ring a registered component needs (AddYafKeyPurpose) must have a current
// 256-bit key, every older key of those rings is 256 bits too, and no two of those rings may share key material. A ring without a current
// key fails the start, except that in Development a ring whose Encryption:Current:<purpose> is unset gets a random key for the process when
// Encryption:AllowEphemeralKey is true, with a warning; a named current key the ring does not hold fails in every environment (plan 0024,
// T8). A host that runs the migrator worker never encrypts and requires no ring. Failures name configuration keys and never quote a key.
internal sealed partial class KeyRingStartupCheck(IServiceProvider services, bool migratorHost) : IStartupCheck
{
    private const int KeySize = 32;
    private const string EphemeralKeyId = "ephemeral";
    private const string AllowEphemeralKeyKey = "Encryption:AllowEphemeralKey";

    private readonly Dictionary<string, KeyRingContent> _ephemeral = new(StringComparer.Ordinal);

    public string Name => "key-rings";

    /// <summary>Gets the ring generated for <paramref name="purpose"/> in Development, or <see langword="null"/> when it has none.</summary>
    internal KeyRingContent? EphemeralRing(string purpose) => _ephemeral.GetValueOrDefault(purpose);

    public async ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var purposes = services.GetYafKeyPurposes();
        if (purposes.Count == 0 || migratorHost)
        {
            return StartupCheckResult.Ok();
        }

        EncryptionOptions options;
        IKeyProvider provider;
        try
        {
            options = services.GetRequiredService<IOptions<EncryptionOptions>>().Value;
            provider = services.GetRequiredService<IKeyProvider>();
        }
        catch (Exception exception) when (exception is OptionsValidationException or InvalidOperationException)
        {
            // The validation of the section reports it.
            return StartupCheckResult.Ok();
        }

        var development = services.GetService<IHostEnvironment>()?.IsDevelopment() == true;
        var problems = new List<(string Key, string Message)>();
        var keys = new List<(string Purpose, string Key, ReadOnlyMemory<byte> Material)>();
        foreach (var purpose in purposes)
        {
            var ring = await provider.GetAsync(purpose, ct).ConfigureAwait(false);
            var currentKey = $"Encryption:Current:{purpose}";
            var current = ring.CurrentKeyId is { } id ? ring.Keys.FirstOrDefault(key => key.Id == id) : null;
            if (ring.CurrentKeyId is null && development && options.AllowEphemeralKey)
            {
                _ephemeral[purpose] = new KeyRingContent(EphemeralKeyId, [new RingKey(EphemeralKeyId, RandomNumberGenerator.GetBytes(KeySize))]);
                Log.EphemeralKeyGenerated(Logger(), purpose, currentKey);
            }
            else if (ring.CurrentKeyId is null)
            {
                var message = $"The ring {purpose} has no current key: set {currentKey} to the id of a 256-bit key of Encryption:Keys:{purpose}.";
                problems.Add((currentKey, development
                    ? $"{message} In Development, {AllowEphemeralKeyKey} set to true uses a random key for the process instead."
                    : message));
            }
            else if (current is null)
            {
                problems.Add((currentKey, $"{currentKey} names a key that the ring {purpose} does not hold: add it to Encryption:Keys:{purpose}."));
            }

            foreach (var ringKey in ring.Keys.Where(ringKey => ringKey.Material.Length != KeySize))
            {
                var key = $"Encryption:Keys:{purpose}:{ringKey.Id}";
                var role = ReferenceEquals(ringKey, current) ? "the current key" : "an older key";
                problems.Add((key, $"{key}, {role} of the ring {purpose}, is not 256 bits: use 32 random bytes."));
            }

            keys.AddRange(ring.Keys.Select(key => (purpose, $"Encryption:Keys:{purpose}:{key.Id}", key.Material)));
        }

        foreach (var (purpose, key, material) in keys)
        {
            foreach (var other in keys.Where(other => string.CompareOrdinal(other.Purpose, purpose) > 0 && other.Material.Span.SequenceEqual(material.Span)))
            {
                problems.Add((key, $"{key} and {other.Key} hold the same key material: each purpose needs keys of its own."));
            }
        }

        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems.Select(problem => problem.Message)), problems[0].Key);
    }

    private ILogger Logger() => (services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger("YAF.Infrastructure.Cryptography");

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.EphemeralKeyGenerated, EventName = nameof(TelemetryCatalog.EphemeralKeyGenerated),
            Level = LogLevel.Warning,
            Message = "{ConfigurationKey} is not set: a random key was generated for the ring {Purpose} in this process, so values it protects cannot be read by another process")]
        public static partial void EphemeralKeyGenerated(ILogger logger, string purpose, string configurationKey);
    }
}
