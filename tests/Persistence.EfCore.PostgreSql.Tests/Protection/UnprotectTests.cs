using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Unprotecting a loaded graph (05 §6: Keys, erased values, clear text before classification; ADR-0011; plan 0023, T27). Each test runs as the
// runtime role, under row-level security, in a database of its own. The ring keys are generated for each scope, so a value is protected and
// unprotected in one scope; a load is simulated by a new data object that holds only the stored columns of the protected one.
[Trait("Category", "Docker")]
public sealed class UnprotectTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Unprotect_DestroyedSubjectKey_YieldsDefaultAndMarksErased()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        await InTransactionAsync(scope, () => scope.Get<IFieldProtector>().ProtectAsync([new ProtectedRow(learner, _tenant)], _ct));
        await InTransactionAsync(scope, () => scope.Get<ISubjectKeys>().DestroyAsync(DataSubjectId.From(learner.DataSubjectId), _ct));
        var loaded = Loaded(learner);

        await scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(loaded, _tenant)], _ct);

        loaded.Email.Should().BeNull();
        loaded.Accommodation.Should().BeNull();
        loaded.RecoveryCode.Should().Be(learner.RecoveryCode);
        loaded.IsErased.Should().BeTrue();
        (await scope.Context.SubjectKeys.IgnoreQueryFilters().CountAsync(_ct)).Should().Be(1);
    }

    [Fact]
    public async Task Unprotect_RoundTripsEachProtection()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        LearnerData[] learners = [NewLearner(1), NewLearner(2)];
        learners[1].Accommodation = null;
        await InTransactionAsync(scope, () => scope.Get<IFieldProtector>().ProtectAsync([.. learners.Select(l => new ProtectedRow(l, _tenant))], _ct));
        LearnerData[] loaded = [Loaded(learners[0]), Loaded(learners[1])];

        await scope.Get<IFieldProtector>().UnprotectAsync([.. loaded.Select(l => new ProtectedRow(l, _tenant))], _ct);

        loaded.Select(l => (l.Email, l.Accommodation, l.RecoveryCode, l.IsErased))
            .Should().Equal(learners.Select(l => (l.Email, l.Accommodation, l.RecoveryCode, false)));
        scope.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task Unprotect_ValueWithoutPrefix_IsReadAsStored()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var loaded = Loaded(NewLearner(1));
        loaded.EmailProtected = SyntheticData.Email(1, "learner");
        loaded.AccommodationProtected = "step-free access (synthetic)";
        loaded.RecoveryCodeProtected = "recovery-0001";

        await scope.Get<IFieldProtector>().UnprotectAsync([new ProtectedRow(loaded, _tenant)], _ct);

        (loaded.Email.Value, loaded.Accommodation, loaded.RecoveryCode, loaded.IsErased)
            .Should().Be((SyntheticData.Email(1, "learner"), "step-free access (synthetic)", "recovery-0001", false));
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

    // A data object as a load materialises it: the mapped columns of the protected one, no clear values.
    private static LearnerData Loaded(LearnerData learner) => new()
    {
        Id = learner.Id,
        DataSubjectId = learner.DataSubjectId,
        FamilyName = learner.FamilyName,
        EmailProtected = learner.EmailProtected,
        EmailHash = learner.EmailHash,
        AccommodationProtected = learner.AccommodationProtected,
        RecoveryCodeProtected = learner.RecoveryCodeProtected,
    };

    // Runs the work in a transaction of the scope's context, through its execution strategy as the unit of work does, and commits.
    private Task InTransactionAsync(IsolationHost.Scope scope, Func<Task> work)
        => scope.Context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await scope.Context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await work().ConfigureAwait(true);
            await transaction.CommitAsync(_ct).ConfigureAwait(true);
        });
}
