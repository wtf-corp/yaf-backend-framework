namespace YAF.Application.Security.Protection;

/// <summary>
/// The keys of one purpose's ring, as an <see cref="IKeyProvider"/> returns them: every key that may still decrypt or verify, and the id of
/// the one that protects and hashes new values.
/// </summary>
public sealed class KeyRingContent
{
    /// <summary>Initializes a new instance of the <see cref="KeyRingContent"/> class.</summary>
    /// <param name="currentKeyId">The id of the current key, one of <paramref name="keys"/>; <see langword="null"/> when the provider has
    /// none for the purpose. The key ring's startup check fails a required ring without a current key outside Development.</param>
    /// <param name="keys">Every key of the ring; empty when the provider has none for the purpose.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public KeyRingContent(string? currentKeyId, IReadOnlyList<RingKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        CurrentKeyId = currentKeyId;
        Keys = keys;
    }

    /// <summary>Gets the id of the key that protects and hashes new values, or <see langword="null"/> when there is none.</summary>
    public string? CurrentKeyId { get; }

    /// <summary>Gets every key of the ring. Any of them decrypts and verifies; a value under a key not listed here cannot be read.</summary>
    public IReadOnlyList<RingKey> Keys { get; }
}
