using YAF.Application.Context;

namespace YAF.Http.Authentication;

/// <summary>
/// What an app stores for an API key (<c>09</c> §3): the key id, a per-key salt, the HMAC-SHA-256 of salt and secret under a pepper key of
/// the <c>api-key-pepper</c> ring, that pepper key's id, the expiry and the owner. It holds no secret: the key cannot be rebuilt from it, and
/// the hash cannot be checked without the pepper.
/// </summary>
/// <remarks>
/// Created by <see cref="ApiKeys.Create"/>; the app keeps every member and returns them unchanged when the key is looked up by its id.
/// </remarks>
public sealed class StoredApiKey
{
    /// <summary>Initializes a new instance of the <see cref="StoredApiKey"/> class, as the app loads it from its store.</summary>
    /// <param name="keyId">The key's id: 32 lower-case hexadecimal digits, the middle part of the key.</param>
    /// <param name="salt">The 16-byte salt the hash was computed with.</param>
    /// <param name="hash">The 32-byte HMAC-SHA-256 of salt and secret.</param>
    /// <param name="pepperKeyId">The id of the <c>api-key-pepper</c> key the hash was computed under.</param>
    /// <param name="expiresAt">When the key stops being accepted.</param>
    /// <param name="owner">The principal the key authenticates as: a user or a service.</param>
    /// <exception cref="ArgumentException"><paramref name="keyId"/> or <paramref name="pepperKeyId"/> is empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="keyId"/>, <paramref name="pepperKeyId"/> or <paramref name="owner"/> is
    /// <see langword="null"/>.</exception>
    public StoredApiKey(
        string keyId,
        ReadOnlyMemory<byte> salt,
        ReadOnlyMemory<byte> hash,
        string pepperKeyId,
        DateTimeOffset expiresAt,
        Principal owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pepperKeyId);
        ArgumentNullException.ThrowIfNull(owner);
        KeyId = keyId;
        Salt = salt;
        Hash = hash;
        PepperKeyId = pepperKeyId;
        ExpiresAt = expiresAt;
        Owner = owner;
    }

    /// <summary>Gets the key's id, by which the store finds it. Not secret: refusals log it.</summary>
    public string KeyId { get; }

    /// <summary>Gets the per-key salt.</summary>
    public ReadOnlyMemory<byte> Salt { get; }

    /// <summary>Gets the HMAC-SHA-256 of salt and secret under the pepper key <see cref="PepperKeyId"/>.</summary>
    public ReadOnlyMemory<byte> Hash { get; }

    /// <summary>Gets the id of the pepper key the hash was computed under, so that a key stays valid after the pepper ring rotates.</summary>
    public string PepperKeyId { get; }

    /// <summary>Gets when the key stops being accepted.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Gets the principal the key authenticates as; its privileges are the owner's.</summary>
    public Principal Owner { get; }

    /// <summary>Returns the key id only.</summary>
    /// <returns>The value of <see cref="KeyId"/>.</returns>
    public override string ToString() => KeyId;
}
