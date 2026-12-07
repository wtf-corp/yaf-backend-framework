namespace YAF.Infrastructure.Cryptography;

/// <summary>
/// The authenticated encryption behind every stored protected value: it seals a plaintext under a 256-bit key into a text that names
/// its suite and its key id, and opens such a text again. The suite of YAF 1 writes <c>yaf1:&lt;key-id&gt;:&lt;base64url(nonce ‖
/// ciphertext ‖ tag)&gt;</c> with AES-256-GCM; a later suite gets a new tag and values move to it by re-encryption. No algorithm is
/// selectable from configuration.
/// </summary>
/// <remarks>
/// The suite holds no key: the key ring resolves the key from the id in the value (<see cref="KeyIdOf"/>) and passes it in. The
/// associated data binds a value to where it is stored (the logical field id, the row id and the tenant id), so a value copied to
/// another field, row or tenant fails to open.
/// </remarks>
public interface ICryptoSuite
{
    /// <summary>Encrypts <paramref name="plaintext"/> under <paramref name="key"/> with a fresh random nonce.</summary>
    /// <param name="key">The key material: exactly 32 bytes.</param>
    /// <param name="keyId">
    /// The id of <paramref name="key"/>, written into the value: a ring key id (<c>[a-z0-9-]{1,32}</c>) or a subject key id
    /// (<c>s.</c> followed by 32 lower-case hexadecimal digits).
    /// </param>
    /// <param name="plaintext">The bytes to protect; may be empty.</param>
    /// <param name="associatedData">The bytes the value is bound to; the same bytes must be passed to <see cref="Open"/>.</param>
    /// <returns>The stored text, which contains neither the plaintext nor the key.</returns>
    /// <exception cref="ArgumentException">The key is not 256 bits, or the key id has neither form.</exception>
    string Seal(ReadOnlySpan<byte> key, string keyId, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData);

    /// <summary>Decrypts and authenticates a value written by <see cref="Seal"/>.</summary>
    /// <param name="key">The key whose id <see cref="KeyIdOf"/> returns for <paramref name="value"/>: exactly 32 bytes.</param>
    /// <param name="value">The stored text.</param>
    /// <param name="associatedData">The bytes the value was sealed with.</param>
    /// <returns>The plaintext.</returns>
    /// <exception cref="ArgumentException">The key is not 256 bits.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The value is not in this suite's format, or it does not authenticate under the key and the associated data (then an
    /// <see cref="System.Security.Cryptography.AuthenticationTagMismatchException"/>). The message never contains the value.
    /// </exception>
    byte[] Open(ReadOnlySpan<byte> key, string value, ReadOnlySpan<byte> associatedData);

    /// <summary>Reads the key id a stored value was sealed under, without decrypting it.</summary>
    /// <param name="value">The stored text.</param>
    /// <returns>The key id: a ring key id, or <c>s.</c> and a subject key id.</returns>
    /// <exception cref="System.Security.Cryptography.CryptographicException">The value is not in this suite's format.</exception>
    string KeyIdOf(string value);
}
