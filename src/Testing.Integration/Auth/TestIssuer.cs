using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using YAF.Core.Ids;

namespace YAF.Testing.Integration.Auth;

/// <summary>
/// The test issuer (<c>15</c> §3.2; plan 0018, T90): an ECDSA P-256 key generated once per process and never written anywhere, tokens
/// signed with it, and the OpenID Connect metadata and key set that <see cref="MetadataHandler"/> serves to the bearer handler in process.
/// </summary>
/// <remarks>
/// The key never changes while the process runs, so <c>client.As</c> signs without a reference to a factory. The authority is an HTTPS
/// address that no network serves. A token's lifetime is checked by the bearer handler against the system clock, not the app's test
/// clock, so tokens are dated by <see cref="TimeProvider.System"/>.
/// </remarks>
internal static class TestIssuer
{
    public const string Issuer = "https://issuer.yaf.test/";

    public const string Audience = "yaf-tests";

    private static readonly ECDsa s_key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    private static readonly string s_keyId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private static readonly JsonWebTokenHandler s_handler = new();

    /// <summary>Creates a token of <paramref name="user"/>, valid for an hour, that lists <paramref name="authenticationMethods"/> as <c>amr</c>.</summary>
    public static string CreateToken(UserId user, IReadOnlyList<string> authenticationMethods) => CreateToken(user, token =>
    {
        if (authenticationMethods.Count > 0)
        {
            token.Claims["amr"] = authenticationMethods.ToArray();
        }
    });

    /// <summary>
    /// Creates a token of <paramref name="user"/>, valid for an hour, after <paramref name="edit"/> has changed its claims, header or
    /// signing credentials; unless it replaced them, the token is signed with the issuer's key (plan 0018, T50).
    /// </summary>
    internal static string CreateToken(UserId user, Action<SecurityTokenDescriptor> edit)
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var token = new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = Audience,
            Claims = new Dictionary<string, object> { ["sub"] = user.Value.ToString() },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(s_key) { KeyId = s_keyId }, SecurityAlgorithms.EcdsaSha256),
        };
        edit(token);
        return s_handler.CreateToken(token);
    }

    /// <summary>Gets the issuer's public key as PEM; anyone can build it from the key set.</summary>
    internal static string PublicKeyPem => s_key.ExportSubjectPublicKeyInfoPem();

    /// <summary>Serves the metadata document at <c>/.well-known/openid-configuration</c> and the public key at <c>/keys</c>.</summary>
    internal sealed class MetadataHandler : HttpMessageHandler
    {
        private readonly string _metadata = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["issuer"] = Issuer,
            ["jwks_uri"] = $"{Issuer}keys",
        });

        private readonly string _keys = KeySet();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri?.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => _metadata,
                "/keys" => _keys,
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }

        private static string KeySet()
        {
            var point = s_key.ExportParameters(includePrivateParameters: false).Q;
            return JsonSerializer.Serialize(new
            {
                keys = new[]
                {
                    new { kty = "EC", use = "sig", alg = "ES256", crv = "P-256", kid = s_keyId, x = Base64Url.EncodeToString(point.X), y = Base64Url.EncodeToString(point.Y) },
                },
            });
        }
    }
}
