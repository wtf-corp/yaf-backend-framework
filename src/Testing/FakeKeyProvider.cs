using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using YAF.Application.Security.Protection;

namespace YAF.Testing;

/// <summary>
/// A key provider for tests: gives every purpose of <see cref="KeyPurposes.All"/> one random 256-bit key, generated on first use and kept for
/// the life of the instance, with the id <c>fake-1</c>. No key is fixed in code, so values protected under one instance cannot be read by
/// another.
/// </summary>
/// <remarks>Refuses to be created in the Production environment. Safe to call from several threads.</remarks>
/// <example>
/// <code>
/// services.AddSingleton&lt;IKeyProvider, FakeKeyProvider&gt;();
/// </code>
/// </example>
public sealed class FakeKeyProvider : IKeyProvider
{
    private const string KeyId = "fake-1";

    private readonly ConcurrentDictionary<string, KeyRingContent> _rings = new(StringComparer.Ordinal);

    /// <summary>Creates a key provider with no key generated yet.</summary>
    /// <param name="environment">The host's environment, when a host creates the fake; <see langword="null"/> in a unit test.</param>
    /// <exception cref="InvalidOperationException"><paramref name="environment"/> is Production.</exception>
    public FakeKeyProvider(IHostEnvironment? environment = null)
    {
        if (environment?.IsProduction() == true)
        {
            throw new InvalidOperationException("FakeKeyProvider is a test double and does not run in the Production environment.");
        }
    }

    /// <inheritdoc />
    public ValueTask<KeyRingContent> GetAsync(string purpose, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(purpose);
        if (!KeyPurposes.All.Contains(purpose, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{purpose}' is not a key purpose; use one of KeyPurposes.All.", nameof(purpose));
        }

        return ValueTask.FromResult(_rings.GetOrAdd(purpose, _ => new KeyRingContent(KeyId, [new RingKey(KeyId, RandomNumberGenerator.GetBytes(32))])));
    }
}
