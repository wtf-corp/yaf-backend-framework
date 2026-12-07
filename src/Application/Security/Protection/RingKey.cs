using YAF.Core.Classification;

namespace YAF.Application.Security.Protection;

/// <summary>
/// One key of a ring, as an <see cref="IKeyProvider"/> returns it to the key ring. Only the key ring reads <see cref="Material"/>; it never
/// returns it to a caller. <see cref="ToString"/> shows the id only.
/// </summary>
public sealed class RingKey
{
    /// <summary>Initializes a new instance of the <see cref="RingKey"/> class.</summary>
    /// <param name="id">The key's id, such as <c>2026-12</c>. Ids are <c>[a-z0-9-]{1,32}</c> (<c>09</c> §6); the key ring's startup check
    /// refuses any other.</param>
    /// <param name="material">The key's bytes: 32 for a usable key. The startup check refuses a current key of another length.</param>
    /// <exception cref="ArgumentException"><paramref name="id"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    public RingKey(string id, ReadOnlyMemory<byte> material)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Material = material;
    }

    /// <summary>Gets the key's id, which every value protected or hashed under the key carries.</summary>
    public string Id { get; }

    /// <summary>Gets the key's bytes. Secret: never logged, never returned by the key ring.</summary>
    [SecretData]
    public ReadOnlyMemory<byte> Material { get; }

    /// <summary>Returns the key's id, never its material.</summary>
    /// <returns>The value of <see cref="Id"/>.</returns>
    public override string ToString() => Id;
}
