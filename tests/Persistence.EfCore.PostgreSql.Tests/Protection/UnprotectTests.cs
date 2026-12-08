using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Unprotecting a loaded graph (05 §6: Keys, erased values, clear text before classification; ADR-0011; plan 0023, T27). Each test runs as the
// runtime role, under row-level security, in a database of its own. The ring keys are generated for each scope, so a value is protected and
// unprotected in one scope; a load is simulated by a new data object that holds only the stored columns of the protected one.
// Plan 0024, T9: a read creates no subject key, zeroes the keys it unwrapped when it throws, and takes a malformed key id as a decrypt failure.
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

    [Fact]
    [Control("S2")]
    public async Task Unprotect_KeyDestroyedAfterTheLookup_CreatesNoKey()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        using var eraser = host.Open(_tenant);
        var learner = NewLearner(1);
        await InTransactionAsync(scope, () => scope.Get<IFieldProtector>().ProtectAsync([new ProtectedRow(learner, _tenant)], _ct));
        var loaded = Loaded(learner);
        var destroyOnFirstRead = new OnFirstRead(async () => await InTransactionAsync(
            eraser, () => eraser.Get<ISubjectKeys>().DestroyAsync(DataSubjectId.From(learner.DataSubjectId), _ct)).ConfigureAwait(true));
        var storeContext = new CourseContext(
            new DbContextOptionsBuilder<CourseContext>(scope.Get<DbContextOptions<CourseContext>>()).AddInterceptors(destroyOnFirstRead).Options,
            scope.Get<IYafDbContextServices>());
        await using var disposeStoreContext = storeContext.ConfigureAwait(true);
        var protector = Protector(scope, Store(scope, storeContext, scope.Get<IKeyRing>()));
        using var commands = host.CountCommands();

        var thrown = await Record.ExceptionAsync(() => InTransactionAsync(
            storeContext, () => protector.UnprotectAsync([new ProtectedRow(loaded, _tenant)], _ct)));

        commands.Commands.Should().NotContain(command => command.Contains("INSERT", StringComparison.OrdinalIgnoreCase));
        thrown.Should().BeNull();
        loaded.Email.Should().BeNull();
        loaded.Accommodation.Should().BeNull();
        loaded.IsErased.Should().BeTrue();
        (await scope.Context.SubjectKeys.IgnoreQueryFilters().Select(row => row.DestroyedAt == null).ToListAsync(_ct)).Should().Equal(false);
    }

    [Fact]
    [Control("S2")]
    public async Task Unprotect_Throws_ZeroesTheUnwrappedKeys()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        LearnerData[] learners = [NewLearner(1), NewLearner(2)];
        await InTransactionAsync(scope, () => scope.Get<IFieldProtector>().ProtectAsync([.. learners.Select(l => new ProtectedRow(l, _tenant))], _ct));
        var ring = new FailingOnSecondUnwrap(scope.Get<IKeyRing>());
        var protector = Protector(scope, Store(scope, scope.Context, ring));

        var unprotect = () => protector.UnprotectAsync([.. learners.Select(l => new ProtectedRow(Loaded(l), _tenant))], _ct);

        await unprotect.Should().ThrowExactlyAsync<CryptographicException>();
        ring.Unwrapped.Should().ContainSingle().Which.Should().HaveCount(32);
        ring.Unwrapped[0].All(b => b == 0).Should().BeTrue("the key unwrapped before the failure is zeroed; its bytes are not printed");
    }

    [Fact]
    [Control("S2")]
    public async Task Unprotect_MalformedSubjectKeyId_IsADecryptFailure()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        await InTransactionAsync(scope, () => scope.Get<IFieldProtector>().ProtectAsync([new ProtectedRow(learner, _tenant)], _ct));
        var protector = Protector(scope, scope.Get<SubjectKeyStore<CourseContext>>(), new MalformedSubjectKeyIds(scope.Get<ICryptoSuite>()));

        var unprotect = () => protector.UnprotectAsync([new ProtectedRow(Loaded(learner), _tenant)], _ct);

        await unprotect.Should().ThrowExactlyAsync<CryptographicException>();
        scope.Events.Should().Contain(e => e.Type == SecurityEventTypes.CryptoDecryptFailed && e.Outcome == SecurityEventOutcome.Failure);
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

    // A protector of the scope as dependency injection builds it, with the subject key store and the crypto suite given.
    private static FieldProtector<CourseContext> Protector(IsolationHost.Scope scope, SubjectKeyStore<CourseContext> store, ICryptoSuite? suite = null)
        => new(scope.Get<IKeyRing>(), suite ?? scope.Get<ICryptoSuite>(), scope.Get<ILookupHasher>(), scope.Context, scope, store,
            scope.Get<SubjectKeyCache<CourseContext>>());

    // A subject key store of the scope on the context and the key ring given.
    private static SubjectKeyStore<CourseContext> Store(IsolationHost.Scope scope, CourseContext context, IKeyRing ring)
        => new(context, ring, scope.Get<SubjectKeyCache<CourseContext>>(), scope, scope.Get<TimeProvider>());

    private Task InTransactionAsync(IsolationHost.Scope scope, Func<Task> work) => InTransactionAsync(scope.Context, work);

    // Runs the work in a transaction of the context, through its execution strategy as the unit of work does, and commits.
    private Task InTransactionAsync(DbContext context, Func<Task> work)
        => context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await work().ConfigureAwait(true);
            await transaction.CommitAsync(_ct).ConfigureAwait(true);
        });

    // Runs the action once, before the first query the context sends.
    private sealed class OnFirstRead(Func<Task> action) : DbCommandInterceptor
    {
        private bool _done;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!_done)
            {
                _done = true;
                await action().ConfigureAwait(true);
            }

            return result;
        }
    }

    // The key ring, except that it keeps each key it unwraps and fails on the second.
    private sealed class FailingOnSecondUnwrap(IKeyRing ring) : IKeyRing
    {
        public List<byte[]> Unwrapped { get; } = [];

        public string CurrentKeyId(string purpose) => ring.CurrentKeyId(purpose);

        public IReadOnlyList<string> KeyIds(string purpose) => ring.KeyIds(purpose);

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
            => ring.Protect(purpose, plaintext, associatedData);

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData)
        {
            if (Unwrapped.Count == 1)
            {
                throw new CryptographicException("The second key does not unwrap (test).");
            }

            var key = ring.Unprotect(purpose, value, associatedData);
            Unwrapped.Add(key);
            return key;
        }

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data) => ring.Hmac(purpose, keyId, data);
    }

    // The crypto suite, except that it reads every subject key id as one not in the format.
    private sealed class MalformedSubjectKeyIds(ICryptoSuite suite) : ICryptoSuite
    {
        public string Seal(ReadOnlySpan<byte> key, string keyId, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
            => suite.Seal(key, keyId, plaintext, associatedData);

        public byte[] Open(ReadOnlySpan<byte> key, string value, ReadOnlySpan<byte> associatedData) => suite.Open(key, value, associatedData);

        public string KeyIdOf(string value)
        {
            var keyId = suite.KeyIdOf(value);
            return keyId.StartsWith("s.", StringComparison.Ordinal) ? "s.not-a-key-id" : keyId;
        }
    }
}
