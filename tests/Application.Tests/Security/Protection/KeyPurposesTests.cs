using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;

namespace Application.Tests.Security.Protection;

// 09 §6 (the seven purposes, each with its own ring; idempotency amended 2026-12-23); 05 §6 (Keys); 04 §10 (IKeyProvider); plan 0023, T4 and
// Q8; plan 0038, T9 and Q4.
public sealed class KeyPurposesTests
{
    [Fact]
    public void All_ListsTheSevenPurposesOf09()
    {
        var all = KeyPurposes.All;

        all.Should().Equal("encryption", "lookup", "redaction", "api-key-pepper", "messaging", "audit", "idempotency");
    }

    [Fact]
    public void RingKey_Material_IsSecretData()
    {
        var material = typeof(RingKey).GetProperty(nameof(RingKey.Material))!;

        material.GetCustomAttribute<SecretDataAttribute>().Should().NotBeNull();
    }

    [Fact]
    public void RingKey_ToString_ShowsNoMaterial()
    {
        var material = RandomNumberGenerator.GetBytes(32);
        var key = new RingKey("k1", material);

        var text = key.ToString();

        text.Should().Be("k1").And.NotContain(Convert.ToBase64String(material)).And.NotContain(Convert.ToHexString(material));
    }

    [Fact]
    public void AddYafKeyPurpose_Twice_RegistersOnce()
    {
        var services = new ServiceCollection();
        services.AddYafKeyPurpose(KeyPurposes.Encryption);
        var count = services.Count;

        services.AddYafKeyPurpose(KeyPurposes.Encryption).AddYafKeyPurpose(KeyPurposes.Lookup);

        using var provider = services.BuildServiceProvider();
        services.Should().HaveCount(count + 1);
        provider.GetYafKeyPurposes().Should().Equal(KeyPurposes.Encryption, KeyPurposes.Lookup);
    }

    [Fact]
    public void AddYafKeyPurpose_UnknownPurpose_Throws()
    {
        var services = new ServiceCollection();

        var add = () => services.AddYafKeyPurpose("Encryption");

        add.Should().Throw<ArgumentException>().WithMessage("*Encryption*").Which.ParamName.Should().Be("purpose");
    }

    [Fact]
    public void GetYafKeyPurposes_NoneRegistered_IsEmpty()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();

        var purposes = provider.GetYafKeyPurposes();

        purposes.Should().BeEmpty();
    }
}
