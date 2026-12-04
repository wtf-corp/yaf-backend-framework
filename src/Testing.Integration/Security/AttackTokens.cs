using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using YAF.Core.Ids;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The tokens of <see cref="TokenAttacks{TEntryPoint, TDbContext}"/> (<c>15</c> §5): each is a token of the test issuer for a new user with
/// one thing changed. Checked against Microsoft.IdentityModel.JsonWebTokens 8.19.2.
/// </summary>
internal static class AttackTokens
{
    /// <summary>Unsigned: no signing credentials make the header's <c>alg</c> <c>none</c> and the signature empty.</summary>
    public static string AlgNone() => Token(token => token.SigningCredentials = null);

    /// <summary>Signed with a new P-256 key under the issuer's key id.</summary>
    public static string OtherKey()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return Token(token => token.SigningCredentials = new SigningCredentials(
            new ECDsaSecurityKey(other) { KeyId = token.SigningCredentials.Key.KeyId }, SecurityAlgorithms.EcdsaSha256));
    }

    /// <summary>Algorithm confusion: HS256 with the issuer's public key, as PEM, for the secret, under the issuer's key id.</summary>
    public static string HmacWithPublicKey() => Token(token => token.SigningCredentials = new SigningCredentials(
        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestIssuer.PublicKeyPem)) { KeyId = token.SigningCredentials.Key.KeyId },
        SecurityAlgorithms.HmacSha256));

    public static string WrongIssuer() => Token(token => token.Issuer = "https://other-issuer.yaf.test/");

    public static string WrongAudience() => Token(token => token.Audience = "other-audience");

    /// <summary>Expired an hour ago, well past any clock skew.</summary>
    public static string Expired() => Token(token =>
    {
        token.IssuedAt = token.NotBefore = token.IssuedAt!.Value.AddHours(-2);
        token.Expires = token.IssuedAt.Value.AddHours(1);
    });

    /// <summary>Valid from an hour from now.</summary>
    public static string NotYetValid() => Token(token =>
    {
        token.NotBefore = token.IssuedAt!.Value.AddHours(1);
        token.Expires = token.NotBefore.Value.AddHours(1);
    });

    public static string MissingSubject() => Token(token => token.Claims.Remove("sub"));

    /// <summary>Above the size limit of the token library's handler, with a claim of that many characters.</summary>
    public static string Oversized() => Token(token => token.Claims["pad"] = new string('a', TokenValidationParameters.DefaultMaximumTokenSizeInBytes));

    private static string Token(Action<SecurityTokenDescriptor> edit) => TestIssuer.CreateToken(UserId.New(), edit);
}
