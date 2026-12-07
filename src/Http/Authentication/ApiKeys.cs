using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using YAF.Application.Context;
using YAF.Application.Security.Protection;

namespace YAF.Http.Authentication;

/// <summary>
/// Creates, parses and verifies API keys (<c>09</c> §3, §6). A key is <c>yaf_&lt;key id&gt;_&lt;secret&gt;</c>: 16 random bytes as
/// lower-case hexadecimal, then 32 random bytes as base64url. It is stored as key id, a 16-byte salt and HMAC-SHA-256(pepper, salt ‖
/// secret) under the current key of the <see cref="KeyPurposes.ApiKeyPepper"/> ring, with that key's id, so a rotation of the pepper keeps
/// older keys valid as long as their pepper key stays in the ring.
/// </summary>
/// <remarks>The ring must hold the <see cref="KeyPurposes.ApiKeyPepper"/> purpose.</remarks>
/// <example>
/// <code>
/// var created = apiKeys.Create(Principal.Service("billing"), time.GetUtcNow().AddDays(90));
/// await store.SaveAsync(created.Stored, ct);   // the app's own store
/// return created.Key;                           // shown once
/// </code>
/// </example>
/// <param name="keyRing">The key ring that holds the pepper.</param>
public sealed class ApiKeys(IKeyRing keyRing)
{
    private const string Prefix = "yaf_";
    private const int KeyIdBytes = 16;
    private const int SecretBytes = 32;
    private const int SaltBytes = 16;
    private const int KeyIdLength = KeyIdBytes * 2;
    private const int SecretStart = 4 + KeyIdLength + 1;
    private const int KeyLength = SecretStart + 43;

    private static readonly SearchValues<char> s_lowerHexDigits = SearchValues.Create("0123456789abcdef");

    private readonly IKeyRing _keyRing = keyRing ?? throw new ArgumentNullException(nameof(keyRing));

    /// <summary>Creates a new key for <paramref name="owner"/>, hashed under the current pepper key.</summary>
    /// <param name="owner">The principal the key authenticates as: a user or a service.</param>
    /// <param name="expiresAt">When the key stops being accepted.</param>
    /// <returns>The key, to show once, and what to store.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="owner"/> is neither a user nor a service.</exception>
    public CreatedApiKey Create(Principal owner, DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (owner.Kind is not (PrincipalKind.User or PrincipalKind.Service))
        {
            throw new ArgumentException("An API key's owner is a user or a service.", nameof(owner));
        }

        var keyId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(KeyIdBytes));
        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretBytes));
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var pepperKeyId = _keyRing.CurrentKeyId(KeyPurposes.ApiKeyPepper);
        var stored = new StoredApiKey(keyId, salt, Hash(pepperKeyId, salt, secret), pepperKeyId, expiresAt, owner);
        return new CreatedApiKey($"{Prefix}{keyId}_{secret}", stored);
    }

    /// <summary>Splits a presented key into its key id and secret, when it has the form of a key.</summary>
    /// <param name="value">The presented key, such as the value of <c>X-Api-Key</c>.</param>
    /// <param name="keyId">The key id, by which to find the stored key; <see langword="null"/> when the value is malformed.</param>
    /// <param name="secret">The secret, to pass to <see cref="Verify"/>; <see langword="null"/> when the value is malformed.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is <c>yaf_</c>, 32 lower-case hexadecimal digits, <c>_</c> and 43
    /// base64url characters of 32 bytes; otherwise <see langword="false"/>.</returns>
    public static bool TryParse(string? value, [NotNullWhen(true)] out string? keyId, [NotNullWhen(true)] out string? secret)
    {
        keyId = null;
        secret = null;
        if (value is null
            || value.Length != KeyLength
            || !value.StartsWith(Prefix, StringComparison.Ordinal)
            || value[SecretStart - 1] != '_'
            || value.AsSpan(Prefix.Length, KeyIdLength).ContainsAnyExcept(s_lowerHexDigits)
            || !Base64Url.IsValid(value.AsSpan(SecretStart), out var decodedLength)
            || decodedLength != SecretBytes)
        {
            return false;
        }

        keyId = value.Substring(Prefix.Length, KeyIdLength);
        secret = value[SecretStart..];
        return true;
    }

    /// <summary>
    /// Checks <paramref name="secret"/> against <paramref name="stored"/> under the pepper key the stored hash names, comparing in constant
    /// time. Expiry and the owner are the caller's to check.
    /// </summary>
    /// <param name="stored">The stored key, found by the key id <see cref="TryParse"/> gave.</param>
    /// <param name="secret">The secret <see cref="TryParse"/> gave.</param>
    /// <returns><see langword="true"/> when the secret is the stored key's; otherwise <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stored"/> or <paramref name="secret"/> is <see langword="null"/>.</exception>
    /// <exception cref="CryptographicException">The stored pepper key id is no longer in the ring; the key is not accepted.</exception>
    public bool Verify(StoredApiKey stored, string secret)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(secret);
        var hash = Hash(stored.PepperKeyId, stored.Salt.Span, secret);
        return CryptographicOperations.FixedTimeEquals(hash, stored.Hash.Span);
    }

    // HMAC-SHA-256(pepper, salt ‖ secret), the secret as its ASCII text.
    private byte[] Hash(string pepperKeyId, ReadOnlySpan<byte> salt, string secret)
    {
        var data = new byte[salt.Length + Encoding.ASCII.GetByteCount(secret)];
        salt.CopyTo(data);
        Encoding.ASCII.GetBytes(secret, data.AsSpan(salt.Length));
        var hash = _keyRing.Hmac(KeyPurposes.ApiKeyPepper, pepperKeyId, data);
        CryptographicOperations.ZeroMemory(data);
        return hash;
    }
}
