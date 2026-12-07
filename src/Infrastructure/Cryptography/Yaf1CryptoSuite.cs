using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;

namespace YAF.Infrastructure.Cryptography;

// The yaf1 suite of 05 §6 and 09 §6: yaf1:<key-id>:<base64url(nonce ‖ ciphertext ‖ tag)>, AES-256-GCM, a 12-byte random nonce and a
// 16-byte tag. A key id is a ring id ([a-z0-9-]{1,32}) or s.<32 lower-case hex digits> for a subject key, which no ring id can be
// (plan 0023, Q7). The AesGcm API is the one of .NET 11 (specs/0023-data-protection-audit/research.md §1). Every failure to read a value
// is a CryptographicException whose message never holds the value (ADR-0011).
internal sealed class Yaf1CryptoSuite : ICryptoSuite
{
    private const string Prefix = "yaf1:";
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int SubjectKeyHexDigits = 32;

    private static readonly SearchValues<char> s_ringKeyIdChars = SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");
    private static readonly SearchValues<char> s_hexDigits = SearchValues.Create("0123456789abcdef");

    public string Seal(ReadOnlySpan<byte> key, string keyId, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
    {
        ArgumentNullException.ThrowIfNull(keyId);
        RequireKeySize(key, nameof(key));
        if (!IsKeyId(keyId))
        {
            throw new ArgumentException("The key id is neither a ring key id nor a subject key id.", nameof(keyId));
        }

        var payload = new byte[NonceSize + plaintext.Length + TagSize];
        var nonce = payload.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plaintext, payload.AsSpan(NonceSize, plaintext.Length), payload.AsSpan(NonceSize + plaintext.Length), associatedData);
        }

        return $"{Prefix}{keyId}:{Base64Url.EncodeToString(payload)}";
    }

    public byte[] Open(ReadOnlySpan<byte> key, string value, ReadOnlySpan<byte> associatedData)
    {
        ArgumentNullException.ThrowIfNull(value);
        RequireKeySize(key, nameof(key));
        var separator = KeyIdEnd(value);

        byte[] payload;
        try
        {
            payload = Base64Url.DecodeFromChars(value.AsSpan(separator + 1));
        }
        catch (FormatException)
        {
            throw NotYaf1();
        }

        if (payload.Length < NonceSize + TagSize)
        {
            throw NotYaf1();
        }

        var plaintext = new byte[payload.Length - NonceSize - TagSize];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(payload.AsSpan(0, NonceSize), payload.AsSpan(NonceSize, plaintext.Length), payload.AsSpan(NonceSize + plaintext.Length), plaintext, associatedData);
        return plaintext;
    }

    public string KeyIdOf(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value[Prefix.Length..KeyIdEnd(value)];
    }

    // The index of the colon after the key id, once the prefix and the key id are checked.
    private static int KeyIdEnd(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            throw NotYaf1();
        }

        var separator = value.IndexOf(':', Prefix.Length, StringComparison.Ordinal);
        if (separator < 0 || !IsKeyId(value.AsSpan(Prefix.Length, separator - Prefix.Length)))
        {
            throw NotYaf1();
        }

        return separator;
    }

    private static bool IsKeyId(ReadOnlySpan<char> keyId) =>
        keyId.StartsWith("s.", StringComparison.Ordinal)
            ? keyId.Length == 2 + SubjectKeyHexDigits && !keyId[2..].ContainsAnyExcept(s_hexDigits)
            : keyId.Length is >= 1 and <= 32 && !keyId.ContainsAnyExcept(s_ringKeyIdChars);

    private static void RequireKeySize(ReadOnlySpan<byte> key, string parameterName)
    {
        if (key.Length != KeySize)
        {
            throw new ArgumentException("The key is not 256 bits.", parameterName);
        }
    }

    private static CryptographicException NotYaf1() => new("The value is not in the yaf1 format.");
}
