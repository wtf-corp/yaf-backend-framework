using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using YAF.Core.Ids;

namespace YAF.Http.Authentication;

/// <summary>
/// Derives the user id of a token's caller from its issuer and subject (<c>09</c> §3; plan 0018, Q7): a UUID version 8 (RFC 9562) whose
/// 122 free bits are the first bits of SHA-256 over the namespace below, the UTF-8 length of the issuer as four bytes, big-endian, the
/// UTF-8 issuer and the UTF-8 subject.
/// </summary>
/// <remarks>
/// The length keeps an issuer and a subject from being shifted into each other, so two providers never give one id. The provider's name
/// is not an input. Apps store these ids: the namespace and the layout never change after a release.
/// </remarks>
internal static class UserIdDerivation
{
    private const int LengthBytes = 4;
    private const int IdBytes = 16;

    // Random, chosen once for YAF (b4e8c873-aff3-5a47-f322-d34be2a04206).
    private static ReadOnlySpan<byte> Namespace => [0xB4, 0xE8, 0xC8, 0x73, 0xAF, 0xF3, 0x5A, 0x47, 0xF3, 0x22, 0xD3, 0x4B, 0xE2, 0xA0, 0x42, 0x06];

    public static UserId Derive(string issuer, string subject)
    {
        var issuerLength = Encoding.UTF8.GetByteCount(issuer);
        var input = new byte[Namespace.Length + LengthBytes + issuerLength + Encoding.UTF8.GetByteCount(subject)];
        Namespace.CopyTo(input);
        BinaryPrimitives.WriteInt32BigEndian(input.AsSpan(Namespace.Length), issuerLength);
        Encoding.UTF8.GetBytes(issuer, input.AsSpan(Namespace.Length + LengthBytes));
        Encoding.UTF8.GetBytes(subject, input.AsSpan(Namespace.Length + LengthBytes + issuerLength));

        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(input, hash);
        var id = hash[..IdBytes];
        id[6] = (byte)((id[6] & 0x0F) | 0x80); // version 8
        id[8] = (byte)((id[8] & 0x3F) | 0x80); // variant 10
        return UserId.From(new Guid(id, bigEndian: true));
    }
}
