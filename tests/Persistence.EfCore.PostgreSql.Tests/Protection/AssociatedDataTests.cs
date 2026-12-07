using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// A protected value is bound to its field, its row and its tenant (05 §6, Format; 09 §1 S2, fail closed; ADR-0011; plan 0023, T27): one
// copied elsewhere does not unprotect, the protector throws, records crypto.decrypt_failed and puts neither the stored text nor a partial
// value in place. Field 0 of the learner is its email, under the learner's subject key; field 1 its accommodation, under the same key; field 2
// its recovery code, under the key ring. Each test protects and unprotects in one scope, whose ring keys are its own.
[Trait("Category", "Docker")]
[Control("S2")]
public sealed class AssociatedDataTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task CopiedToOtherRow_Throws(int field)
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var (source, target) = await ProtectTwoAsync(scope);
        target.SetStored(field, source.GetStored(field));

        var unprotect = () => scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(target, _tenant)], _ct);

        await unprotect.Should().ThrowAsync<CryptographicException>();
        target.GetClear(field).Should().BeNull();
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public async Task CopiedToOtherField_Throws(int from, int to)
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var (_, target) = await ProtectTwoAsync(scope);
        target.SetStored(to, target.GetStored(from));

        var unprotect = () => scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(target, _tenant)], _ct);

        await unprotect.Should().ThrowAsync<CryptographicException>();
        target.GetClear(to).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task CopiedToOtherTenant_Throws(int field)
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var (_, target) = await ProtectTwoAsync(scope);
        var copy = Only(target, field);

        var unprotect = () => scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(copy, TenantId.New())], _ct);

        await unprotect.Should().ThrowAsync<CryptographicException>();
        copy.GetClear(field).Should().BeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Mismatch_RecordsDecryptFailed(int field)
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var (source, target) = await ProtectTwoAsync(scope);
        var stored = source.GetStored(field)!;
        target.SetStored(field, stored);

        var unprotect = () => scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(target, _tenant)], _ct);

        await unprotect.Should().ThrowAsync<CryptographicException>();
        scope.Events.Should().ContainSingle().Which.Should().Match<SecurityEvent>(e =>
            e.Type == SecurityEventTypes.CryptoDecryptFailed
            && e.Severity == SecurityEventSeverity.Critical
            && e.Outcome == SecurityEventOutcome.Failure
            && !(e.Reason ?? string.Empty).Contains(stored, StringComparison.Ordinal));
    }

    // Protects two learners in one committed transaction and returns them as two loads would materialise them.
    private async Task<(IProtectedData Source, IProtectedData Target)> ProtectTwoAsync(IsolationHost.Scope scope)
    {
        LearnerData[] learners = [NewLearner(1), NewLearner(2)];
        await scope.Context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await scope.Context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await scope.Get<IFieldProtector>().ProtectAsync([.. learners.Select(l => new ProtectedRow(l, _tenant))], _ct).ConfigureAwait(true);
            await transaction.CommitAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return (Only(learners[0], 0, 1, 2), Only(learners[1], 0, 1, 2));
    }

    private static LearnerData NewLearner(int index)
    {
        var id = LearnerId.New().Value;
        return new LearnerData
        {
            Id = id,
            DataSubjectId = id,
            Email = EmailAddress.Create(SyntheticData.Email(index, "learner")).Value,
            FamilyName = $"Learner-{index:D4}",
            Accommodation = "step-free access (synthetic)",
            RecoveryCode = $"recovery-{index:D4}",
        };
    }

    // A data object as a load materialises it, with the stored text of the given fields only and no clear values.
    private static IProtectedData Only(IProtectedData learner, params int[] fields)
    {
        IProtectedData loaded = new LearnerData { Id = learner.RowId, DataSubjectId = learner.DataSubject!.Value.Value };
        foreach (var field in fields)
        {
            loaded.SetStored(field, learner.GetStored(field));
        }

        return loaded;
    }
}
