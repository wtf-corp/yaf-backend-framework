using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Http.Authentication;

namespace Http.Tests.Authentication;

// 09 §3 (API key) and §6 (API key hashing): a key is yaf_<key id>_<secret>, stored as key id, salt and HMAC-SHA-256 under the pepper
// ring with the pepper key's id, so a pepper rotation keeps old keys valid; the secret is compared in constant time. Http.Tests does not
// reference YAF.Infrastructure, so the ring is a hand-written double (plan 0023, round 4).
public sealed class ApiKeyHashTests
{
    private static readonly DateTimeOffset s_expiresAt = new(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly PepperRing _ring = new("pepper-1");
    private readonly Principal _owner = Principal.User(UserId.From(Guid.Parse("0193a5a0-0000-7000-8000-000000000001")));

    [Fact]
    public void Create_ThenVerify_Succeeds()
    {
        var keys = new ApiKeys(_ring);
        var created = keys.Create(_owner, s_expiresAt);
        var secret = SecretOf(created);

        var verified = keys.Verify(created.Stored, secret);

        verified.Should().BeTrue();
        created.Stored.Owner.Should().BeSameAs(_owner);
        created.Stored.ExpiresAt.Should().Be(s_expiresAt);
        created.Stored.PepperKeyId.Should().Be("pepper-1");
    }

    [Fact]
    public void Create_Format_IsYafKeyIdSecret()
    {
        var created = new ApiKeys(_ring).Create(_owner, s_expiresAt);

        created.Key.Should().MatchRegex("^yaf_[0-9a-f]{32}_[A-Za-z0-9_-]{43}$");
        created.Key.Should().StartWith($"yaf_{created.Stored.KeyId}_");
        created.Stored.Salt.Length.Should().Be(16);
        created.Stored.Hash.Length.Should().Be(32);
    }

    [Fact]
    public void Create_ForAnonymousOrSystem_Throws()
    {
        var keys = new ApiKeys(_ring);

        keys.Invoking(k => k.Create(Principal.Anonymous, s_expiresAt)).Should().Throw<ArgumentException>();
        keys.Invoking(k => k.Create(Principal.System("cron:test"), s_expiresAt)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Verify_OtherSecret_Fails()
    {
        var keys = new ApiKeys(_ring);
        var created = keys.Create(_owner, s_expiresAt);
        var otherSecret = SecretOf(keys.Create(_owner, s_expiresAt));

        var verified = keys.Verify(created.Stored, otherSecret);

        verified.Should().BeFalse();
    }

    [Fact]
    public void Verify_UnderOlderPepperKey_Succeeds()
    {
        var keys = new ApiKeys(_ring);
        var created = keys.Create(_owner, s_expiresAt);
        var secret = SecretOf(created);
        _ring.Rotate("pepper-2");

        var verified = keys.Verify(created.Stored, secret);

        verified.Should().BeTrue();
        created.Stored.PepperKeyId.Should().Be("pepper-1");
        keys.Create(_owner, s_expiresAt).Stored.PepperKeyId.Should().Be("pepper-2");
    }

    [Fact]
    public void Hash_IsHmacOfSaltAndSecretUnderThePepper()
    {
        var created = new ApiKeys(_ring).Create(_owner, s_expiresAt);
        byte[] data = [.. created.Stored.Salt.Span, .. Encoding.ASCII.GetBytes(SecretOf(created))];
        byte[] otherSalt = [.. RandomNumberGenerator.GetBytes(16), .. Encoding.ASCII.GetBytes(SecretOf(created))];
        _ring.Rotate("pepper-2");

        var hash = created.Stored.Hash.ToArray();

        hash.Should().Equal(HMACSHA256.HashData(_ring.KeyOf("pepper-1"), data));
        hash.Should().NotEqual(HMACSHA256.HashData(_ring.KeyOf("pepper-2"), data));
        hash.Should().NotEqual(HMACSHA256.HashData(_ring.KeyOf("pepper-1"), otherSalt));
        hash.Should().NotEqual(SHA256.HashData(data));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("key_0123456789abcdef0123456789abcdef_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("yaf_0123456789ABCDEF0123456789abcdef_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("yaf_0123456789abcdef0123456789abcdef-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("yaf_0123456789abcdef0123456789abcdef_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("yaf_0123456789abcdef0123456789abcdef_AAAAAAAAAAAAAAAAAAAAA AAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("yaf_0123456789abcdef0123456789abcdef_AAAAAAAAAAAAAAAAAAAAA+AAAAAAAAAAAAAAAAAAAAA")]
    public void TryParse_Malformed_ReturnsFalse(string? value)
    {
        var parsed = ApiKeys.TryParse(value, out var keyId, out var secret);

        parsed.Should().BeFalse();
        keyId.Should().BeNull();
        secret.Should().BeNull();
    }

    [Fact]
    public void Stored_HoldsNoSecret()
    {
        var created = new ApiKeys(_ring).Create(_owner, s_expiresAt);
        var secret = SecretOf(created);

        var texts = typeof(StoredApiKey).GetProperties().Select(p => p.GetValue(created.Stored)?.ToString() ?? string.Empty).ToList();

        typeof(StoredApiKey).GetProperties().Select(p => p.Name).Should()
            .BeEquivalentTo(["KeyId", "Salt", "Hash", "PepperKeyId", "ExpiresAt", "Owner"]);
        texts.Should().NotContain(text => text.Contains(secret, StringComparison.Ordinal));
        created.ToString().Should().NotContain(secret);
    }

    [Fact]
    public void Verify_IsConstantTime()
    {
        var verify = typeof(ApiKeys).GetMethod(nameof(ApiKeys.Verify))!;

        var called = CalledMethods(verify);

        called.Should().Contain(m => m.DeclaringType == typeof(CryptographicOperations) && m.Name == nameof(CryptographicOperations.FixedTimeEquals));
        called.Should().NotContain(m => m.Name == "SequenceEqual");
    }

    private static string SecretOf(CreatedApiKey created)
    {
        ApiKeys.TryParse(created.Key, out _, out var secret).Should().BeTrue();
        return secret!;
    }

    // The methods a method's IL calls: every call or callvirt opcode followed by a token that resolves to a method.
    private static List<MethodBase> CalledMethods(MethodInfo method)
    {
        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var called = new List<MethodBase>();
        for (var i = 0; i + 4 < il.Length; i++)
        {
            if (il[i] != OpCodes.Call.Value && il[i] != OpCodes.Callvirt.Value)
            {
                continue;
            }

            try
            {
                called.Add(method.Module.ResolveMethod(BitConverter.ToInt32(il, i + 1))!);
            }
            catch (ArgumentException)
            {
                // Not a method token: the byte was an operand, not an opcode.
            }
        }

        return called;
    }

    // A ring of the api-key-pepper purpose with generated keys; only Hmac is used by API keys.
    private sealed class PepperRing : IKeyRing
    {
        private readonly Dictionary<string, byte[]> _keys = [];
        private string _current = string.Empty;

        public PepperRing(string currentKeyId) => Rotate(currentKeyId);

        public void Rotate(string newKeyId)
        {
            _keys[newKeyId] = RandomNumberGenerator.GetBytes(32);
            _current = newKeyId;
        }

        public byte[] KeyOf(string keyId) => _keys[keyId];

        public string CurrentKeyId(string purpose) => Pepper(purpose, _current);

        public IReadOnlyList<string> KeyIds(string purpose) => Pepper(purpose, _keys.Keys.ToList());

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data)
        {
            Pepper(purpose, keyId);
            return _keys.TryGetValue(keyId, out var key) ? HMACSHA256.HashData(key, data) : throw new CryptographicException("Unknown key id.");
        }

        private static T Pepper<T>(string purpose, T value) =>
            purpose == KeyPurposes.ApiKeyPepper ? value : throw new ArgumentException("Only the pepper ring is used.", nameof(purpose));
    }
}
