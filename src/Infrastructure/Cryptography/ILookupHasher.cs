namespace YAF.Infrastructure.Cryptography;

/// <summary>
/// Hashes the value of a <c>[Searchable]</c> member for its companion column <c>&lt;name&gt;_hash</c>, so an equality lookup works without
/// the clear value being stored (<c>05</c> §6, Searchable members; <c>09</c> §6). A hash is <c>&lt;key id&gt;:&lt;base64url(HMAC-SHA-256)&gt;</c>
/// of the value normalised to Unicode NFC, trimmed and lower-cased with the invariant culture, under a key of the <c>lookup</c> ring, never
/// the encryption key.
/// </summary>
/// <remarks>
/// <para>
/// Store <see cref="Hash"/>; to find a row, compare the column with every one of <see cref="Candidates"/>, so a row hashed under an older
/// key of the ring is still found and a rotation of the ring needs no outage. Values that differ only in case, in surrounding white space or
/// in their Unicode composition have the same hash.
/// </para>
/// <para>
/// Registered as a scoped service by <see cref="YafEncryptionServiceCollectionExtensions.AddYafEncryption"/>; the <c>lookup</c> ring must
/// have a current key. No member logs or returns the value.
/// </para>
/// </remarks>
public interface ILookupHasher
{
    /// <summary>Hashes <paramref name="value"/> under the current key of the <c>lookup</c> ring, the form a row stores.</summary>
    /// <param name="value">The clear value.</param>
    /// <returns>The hash, <c>&lt;key id&gt;:&lt;base64url(HMAC-SHA-256)&gt;</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The <c>lookup</c> ring has no current key; the message names <c>Encryption:Current:lookup</c>.
    /// </exception>
    string Hash(string value);

    /// <summary>Hashes <paramref name="value"/> under every key of the <c>lookup</c> ring, the hashes a lookup compares the column with.</summary>
    /// <param name="value">The clear value.</param>
    /// <returns>One hash per key of the ring, in the form of <see cref="Hash"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    IReadOnlyList<string> Candidates(string value);
}
