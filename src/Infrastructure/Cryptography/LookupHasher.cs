using System.Buffers.Text;
using System.Text;
using YAF.Application.Security.Protection;

namespace YAF.Infrastructure.Cryptography;

// 05 §6 (Searchable members); 09 §6; plan 0023, T13 and Q7. HMAC-SHA-256 under the lookup ring only, through the key ring, which holds the
// keys, records crypto.key_missing and counts the operation. Scoped, as the key ring is.
internal sealed class LookupHasher(IKeyRing keyRing) : ILookupHasher
{
    public string Hash(string value)
    {
        var data = Normalise(value);
        return HashUnder(keyRing.CurrentKeyId(KeyPurposes.Lookup), data);
    }

    public IReadOnlyList<string> Candidates(string value)
    {
        var data = Normalise(value);
        return [.. keyRing.KeyIds(KeyPurposes.Lookup).Select(keyId => HashUnder(keyId, data))];
    }

    private string HashUnder(string keyId, byte[] data) => $"{keyId}:{Base64Url.EncodeToString(keyRing.Hmac(KeyPurposes.Lookup, keyId, data))}";

    // NFC, trimmed, lower-cased with the invariant culture (Q7). Lower case is the stored format, so CA1308's upper case is not an option:
    // each Unicode scalar is lowered with Rune.ToLowerInvariant, as SnakeCaseNamingConvention lowers its characters.
    private static byte[] Normalise(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var normalised = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormC).Trim().EnumerateRunes())
        {
            normalised.Append(Rune.ToLowerInvariant(rune));
        }

        return Encoding.UTF8.GetBytes(normalised.ToString());
    }
}
