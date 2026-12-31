using System.Reflection;
using YAF.Application.Idempotency;
using YAF.Application.Pipeline;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace Application.Tests.Idempotency;

public sealed class IdempotencyContractTests
{
    [Fact]
    public void Errors_AreTheThreeDeclared()
    {
        IdempotencyErrors.KeyReused.Code.Should().Be("core.idempotency.key_reused");
        IdempotencyErrors.KeyReused.Kind.Should().Be(ErrorKind.Conflict);
        IdempotencyErrors.InProgress.Code.Should().Be("core.idempotency.in_progress");
        IdempotencyErrors.InProgress.Kind.Should().Be(ErrorKind.Conflict);
        IdempotencyErrors.TenantRequired.Code.Should().Be("core.idempotency.tenant_required");
        IdempotencyErrors.TenantRequired.Kind.Should().Be(ErrorKind.Validation);
    }

    [Fact]
    public void IdempotentAttribute_TargetsClassesOnly()
    {
        var usage = typeof(IdempotentAttribute).GetCustomAttribute<AttributeUsageAttribute>();

        usage.Should().NotBeNull();
        usage!.ValidOn.Should().Be(AttributeTargets.Class);
        usage.AllowMultiple.Should().BeFalse();
        usage.Inherited.Should().BeFalse();
    }

    [Fact]
    public void Claim_KnowsItsFourOutcomes()
    {
        var stored = new StoredIdempotencyResult(new byte[] { 1, 2 }, YafTaxonomy.Public.Value, protectedKeyId: null);
        var replay = IdempotencyClaim.Replay(stored);

        IdempotencyClaim.None.Should().BeEquivalentTo(new { IsInProgress = false, IsReused = false, Stored = (StoredIdempotencyResult?)null });
        replay.Should().BeEquivalentTo(new { IsInProgress = false, IsReused = false });
        replay.Stored.Should().BeSameAs(stored);
        IdempotencyClaim.InProgress.Should().BeEquivalentTo(new { IsInProgress = true, IsReused = false, Stored = (StoredIdempotencyResult?)null });
        IdempotencyClaim.Reused.Should().BeEquivalentTo(new { IsInProgress = false, IsReused = true, Stored = (StoredIdempotencyResult?)null });
    }

    [Fact]
    public void Replay_WithoutAStoredResult_Throws()
    {
        var act = () => IdempotencyClaim.Replay(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void StoredIdempotencyResult_ReadsBackItsMembers()
    {
        ReadOnlyMemory<byte> value = new byte[] { 1, 2 };

        var ciphertext = new StoredIdempotencyResult(value, YafTaxonomy.Personal.Value, "key-1");
        var withoutValue = new StoredIdempotencyResult(value: null, YafTaxonomy.Public.Value, protectedKeyId: null);

        ciphertext.Value.Should().Be(value);
        ciphertext.Classification.Should().Be(YafTaxonomy.Personal.Value);
        ciphertext.ProtectedKeyId.Should().Be("key-1");
        withoutValue.Value.Should().BeNull();
        withoutValue.Classification.Should().Be(YafTaxonomy.Public.Value);
        withoutValue.ProtectedKeyId.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void StoredIdempotencyResult_BlankClassification_Throws(string classification)
    {
        var act = () => new StoredIdempotencyResult(value: null, classification, protectedKeyId: null);

        act.Should().ThrowExactly<ArgumentException>().WithParameterName(nameof(classification));
    }
}
