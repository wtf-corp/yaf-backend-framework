using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Http.Tests.Authentication;

/// <summary>
/// An OpenID Connect issuer in the test process: an RSA key generated for the instance and never written anywhere, the metadata document
/// and the key set that <see cref="MetadataHandler"/> serves, and tokens signed with that key.
/// </summary>
/// <remarks>
/// The authority is an HTTPS address that no network serves: the bearer handler reads the metadata through <see cref="MetadataHandler"/>,
/// set as its back channel, so validation runs exactly as against a real provider.
/// </remarks>
internal sealed class InProcessIssuer : IDisposable
{
    public const string Authority = "https://issuer.example.test/";

    public const string Audience = "conference-api";

    private const string KeyId = "test-key-1";

    private readonly RSA _rsa = RSA.Create(2048);

    public InProcessIssuer()
    {
        var parameters = _rsa.ExportParameters(includePrivateParameters: false);
        var metadata = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["issuer"] = Authority,
            ["jwks_uri"] = $"{Authority}keys",
        });
        var keys = JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new { kty = "RSA", use = "sig", alg = "RS256", kid = KeyId, n = Base64Url.EncodeToString(parameters.Modulus), e = Base64Url.EncodeToString(parameters.Exponent) },
            },
        });
        MetadataHandler = new DocumentHandler(metadata, keys);
    }

    public HttpMessageHandler MetadataHandler { get; }

    /// <summary>Signing credentials of the algorithm-confusion attack: HS256 with the bytes of the issuer's public key as the secret.</summary>
    public SigningCredentials SymmetricWithThePublicKey =>
        new(new SymmetricSecurityKey(_rsa.ExportRSAPublicKey()) { KeyId = KeyId }, SecurityAlgorithms.HmacSha256);

    /// <summary>Creates a token that the host accepts, after <paramref name="change"/> has altered its description.</summary>
    public string CreateToken(Action<SecurityTokenDescriptor>? change = null)
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Authority,
            Audience = Audience,
            Claims = new Dictionary<string, object> { ["sub"] = "user-0001" },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256),
        };
        change?.Invoke(descriptor);
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    public void Dispose()
    {
        MetadataHandler.Dispose();
        _rsa.Dispose();
    }

    private sealed class DocumentHandler(string metadata, string keys) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri?.AbsolutePath switch
            {
                "/.well-known/openid-configuration" => metadata,
                "/keys" => keys,
                _ => null,
            };
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
