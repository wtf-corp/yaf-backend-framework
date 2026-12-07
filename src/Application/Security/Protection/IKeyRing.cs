namespace YAF.Application.Security.Protection;

/// <summary>
/// Protects, unprotects and hashes with the keys of one purpose's ring (<c>05</c> §6, <c>09</c> §6; ADR-0011). Every purpose has a ring of
/// its own; new values are protected under the ring's current key, and any key of the ring unprotects and verifies, so a key can be
/// rotated without an outage. Key material never leaves the ring: no member returns it.
/// </summary>
/// <remarks>
/// Implemented by <c>YAF.Infrastructure</c>; a purpose is required at startup only once a component has registered it with
/// <see cref="KeyPurposeServiceCollectionExtensions.AddYafKeyPurpose"/>. Each member throws <see cref="ArgumentException"/> for a purpose
/// not in <see cref="KeyPurposes.All"/>.
/// </remarks>
public interface IKeyRing
{
    /// <summary>Gets the id of the key that protects and hashes new values of <paramref name="purpose"/>.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>.</param>
    /// <returns>The current key id.</returns>
    string CurrentKeyId(string purpose);

    /// <summary>Gets the ids of every key of <paramref name="purpose"/>'s ring, the current one included.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>.</param>
    /// <returns>The key ids; any of them unprotects and verifies.</returns>
    IReadOnlyList<string> KeyIds(string purpose);

    /// <summary>Encrypts <paramref name="plaintext"/> under the current key of <paramref name="purpose"/>.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>.</param>
    /// <param name="plaintext">The bytes to protect.</param>
    /// <param name="associatedData">Bytes bound to the value and not stored in it, such as the field id, row id and tenant id; the same
    /// bytes must be passed to <see cref="Unprotect"/>.</param>
    /// <returns>The stored form, which carries the suite's version and the key id, such as <c>yaf1:&lt;key-id&gt;:&lt;data&gt;</c>.</returns>
    string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData);

    /// <summary>Decrypts a value <see cref="Protect"/> returned, under the key whose id it carries.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>: the purpose the value was protected for.</param>
    /// <param name="value">The stored form.</param>
    /// <param name="associatedData">The associated data the value was protected with.</param>
    /// <returns>The clear bytes.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The key id is not in the ring (security event
    /// <c>crypto.key_missing</c>), or the value or its associated data was altered (<c>crypto.decrypt_failed</c>). The stored text is never
    /// returned in its place.</exception>
    byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData);

    /// <summary>Computes HMAC-SHA-256 of <paramref name="data"/> under one key of <paramref name="purpose"/>'s ring.</summary>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>, such as <see cref="KeyPurposes.Lookup"/> or <see cref="KeyPurposes.ApiKeyPepper"/>.</param>
    /// <param name="keyId">The key to use: <see cref="CurrentKeyId"/> for a new hash, the recorded id to verify an older one.</param>
    /// <param name="data">The bytes to hash.</param>
    /// <returns>The 32-byte MAC.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException"><paramref name="keyId"/> is not in the ring.</exception>
    byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data);
}
