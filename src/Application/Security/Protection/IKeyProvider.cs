namespace YAF.Application.Security.Protection;

/// <summary>
/// Where the key ring gets its keys (<c>04</c> §10, <c>05</c> §6): configuration and secret stores, or a key management service through its
/// adapter package. Only the key ring calls it; application code protects and hashes through <see cref="IKeyRing"/>.
/// </summary>
public interface IKeyProvider
{
    /// <summary>Reads the keys of one purpose's ring.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The ring's keys and its current key id; an empty content when the provider holds no key for the purpose.</returns>
    /// <exception cref="ArgumentException"><paramref name="purpose"/> is not one of <see cref="KeyPurposes.All"/>.</exception>
    ValueTask<KeyRingContent> GetAsync(string purpose, CancellationToken ct);
}
