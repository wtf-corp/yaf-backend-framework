using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Protecting a graph before it is saved (05 §6; 09 §6; ADR-0011; plan 0023, T26). Each test runs as the runtime role, under row-level
// security, in a database of its own, with ring keys generated for the host (TestKeys). The learner of the test model has a searchable
// personal email and a sensitive accommodation under its subject's key, a secret recovery code under the ring and a family name in clear.
[Trait("Category", "Docker")]
[Control("C-CR-1")]
public sealed class FieldProtectionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Protect_PersonalMember_StoresCiphertextWithTheSubjectKeyId()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);

        var key = await scope.Context.SubjectKeys.SingleAsync(_ct);
        key.SubjectId.Should().Be(learner.DataSubjectId);
        learner.EmailProtected.Should().StartWith($"yaf1:s.{key.Id:N}:").And.NotContain("learner-0001");
        learner.AccommodationProtected.Should().StartWith($"yaf1:s.{key.Id:N}:");
    }

    [Fact]
    public async Task Protect_LongestValueOfEachMember_FitsItsColumn()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        learner.Email = EmailAddress.Create(new string('a', 64) + "@" + new string('b', 184) + ".test").Value;
        learner.Accommodation = new string('€', 500);
        learner.RecoveryCode = new string('€', 64);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)], save: true);

        var column = scope.Context.Model.FindEntityType(typeof(LearnerData))!.FindProperty(nameof(LearnerData.AccommodationProtected))!;
        learner.AccommodationProtected!.Length.Should().Be(column.GetMaxLength());
        (await scope.Context.Learners.CountAsync(_ct)).Should().Be(1);
    }

    [Fact]
    public async Task Protect_SecretMember_UsesTheEncryptionRingsCurrentKey()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);

        var associatedData = AssociatedData("Learner.IMemento.RecoveryCode", learner.Id, _tenant);
        learner.RecoveryCodeProtected.Should().StartWith("yaf1:test:");
        scope.Get<IKeyRing>().Unprotect(KeyPurposes.Encryption, learner.RecoveryCodeProtected!, associatedData)
            .Should().Equal(Encoding.UTF8.GetBytes(learner.RecoveryCode));
    }

    [Fact]
    public async Task Protect_Searchable_WritesTheHash()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);

        learner.EmailHash.Should().Be(scope.Get<ILookupHasher>().Hash(learner.Email.Value)).And.StartWith("test:");
    }

    [Fact]
    public async Task Protect_StoredInClear_LeavesThePlainColumn()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)], save: true);

        var stored = await scope.Context.Database.SqlQuery<string>($"SELECT family_name AS \"Value\" FROM learners").ToListAsync(_ct);
        stored.Should().Equal("Learner-0001");
    }

    [Fact]
    public async Task Protect_Graph_ResolvesSubjectKeysInOneLookup()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        ProtectedRow[] rows = [new(NewLearner(1), _tenant), new(NewLearner(2), _tenant), new(NewLearner(3), _tenant)];
        using var scope = host.Open(_tenant);
        await ProtectAsync(scope, rows);
        using var counter = host.CountCommands();

        await ProtectAsync(scope, rows);

        counter.Commands.Where(text => text.Contains("yaf_subject_keys", StringComparison.Ordinal)).Should().ContainSingle();
    }

    [Fact]
    public async Task Protect_NoDataSubjectMemento_UsesTheRing()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var data = new NoDataSubjectData(Guid.CreateVersion7());
        using var counter = host.CountCommands();

        await ProtectAsync(scope, [new ProtectedRow(data, _tenant)]);

        data.Stored.Should().StartWith("yaf1:test:");
        counter.Commands.Should().NotContain(text => text.Contains("yaf_subject_keys", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Protect_NullClearValue_StoresNull()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        learner.Accommodation = null;
        learner.AccommodationProtected = "yaf1:test:c3RhbGU";

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);

        learner.AccommodationProtected.Should().BeNull();
    }

    [Fact]
    public async Task Protect_FieldEqualToItsOriginal_KeepsStoredTextAndHash()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);
        var before = Stored(learner);

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant, Clear(learner))]);

        Stored(learner).Should().Equal(before);
    }

    [Fact]
    public async Task Protect_FieldDifferingFromItsOriginal_IsProtectedAgain()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = host.Open(_tenant);
        var learner = NewLearner(1);
        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant)]);
        var before = Stored(learner);
        var originals = Clear(learner);
        learner.Email = EmailAddress.Create(SyntheticData.Email(2, "learner")).Value;

        await ProtectAsync(scope, [new ProtectedRow(learner, _tenant, originals)]);

        learner.EmailProtected.Should().NotBe(before[0]);
        learner.EmailHash.Should().Be(scope.Get<ILookupHasher>().Hash(learner.Email.Value));
        Stored(learner)[2..].Should().Equal(before[2..]);
    }

    [Fact]
    public void ModelWithoutProtectedFields_RequiresNoRing()
    {
        var services = new ServiceCollection();
        services.AddYafDbContext<TransactionScopeHost.NoteContext>(_ => { });

        using var provider = services.BuildServiceProvider();

        provider.GetYafKeyPurposes().Should().NotContain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
    }

    [Fact]
    public void ContextWithProtectedFields_RequiresEncryptionAndLookup()
    {
        var services = new ServiceCollection();
        services.AddYafDbContext<CourseContext>(_ => { });

        using var provider = services.BuildServiceProvider();

        provider.GetYafKeyPurposes().Should().Contain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
    }

    [Fact]
    public void ContextWithProtectedFieldsBehindAnInternalSet_RequiresEncryptionAndLookup()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        services.AddYafDbContext<SecretsContext>(_ => { });

        using var provider = services.BuildServiceProvider();

        // The registration creates no context; creating one here only shows CA1812 that the class is used.
        using var scope = provider.CreateScope();
        using var context = new SecretsContext(new DbContextOptions<SecretsContext>(), scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

        typeof(SecretsContext).Should().NotBeAssignableTo<ISubjectKeysDbContext>();
        provider.GetYafKeyPurposes().Should().Contain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
    }

    // The cohort's set type has no protected field; only its owned mentors, reached through the child collection, have one (#1258).
    [Fact]
    public void Add_ProtectedOwnedCollectionBehindUnprotectedSet_RegistersTheProtector()
    {
        var services = new ServiceCollection();
        services.AddYafDbContext<CohortContext>(_ => { });

        using var provider = services.BuildServiceProvider();

        typeof(CohortContext).Should().NotBeAssignableTo<ISubjectKeysDbContext>();
        typeof(CohortData).Should().NotBeAssignableTo<IProtectedData>();
        typeof(MentorData).Should().BeAssignableTo<IProtectedData>();
        provider.GetYafKeyPurposes().Should().Contain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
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

    // The stored text and hash of each column of the learner, in the order of its columns.
    private static string?[] Stored(LearnerData learner)
        => [learner.EmailProtected, learner.EmailHash, learner.AccommodationProtected, learner.RecoveryCodeProtected];

    // The clear bytes of each field, as a load would have unprotected them.
    private static byte[]?[] Clear(IProtectedData data) => [.. Enumerable.Range(0, data.ProtectedFields.Count).Select(data.GetClear)];

    // The field id in UTF-8, one zero byte, the row id and the tenant id as 16 bytes each in RFC 9562 order (05 §6).
    private static byte[] AssociatedData(string fieldId, Guid rowId, TenantId tenant)
    {
        var data = new byte[Encoding.UTF8.GetByteCount(fieldId) + 33];
        var length = Encoding.UTF8.GetBytes(fieldId, data);
        rowId.TryWriteBytes(data.AsSpan(length + 1, 16), bigEndian: true, out _);
        tenant.Value.TryWriteBytes(data.AsSpan(length + 17, 16), bigEndian: true, out _);
        return data;
    }

    // Protects the rows in a transaction of the scope's context, through its execution strategy as the unit of work does, saves the context
    // when asked, and commits.
    private Task ProtectAsync(IsolationHost.Scope scope, IReadOnlyList<ProtectedRow> rows, bool save = false)
        => scope.Context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var transaction = await scope.Context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using var disposeTransaction = transaction.ConfigureAwait(true);
            await scope.Get<IFieldProtector>().ProtectAsync(rows, _ct).ConfigureAwait(true);
            if (save)
            {
                scope.Context.AddRange(rows.Select(row => row.Data));
                await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
            }

            await transaction.CommitAsync(_ct).ConfigureAwait(true);
        });

    // The data object of a memento marked [NoDataSubject]: its personal member is under the key ring, and it has no data subject.
    private sealed class NoDataSubjectData(Guid rowId) : IProtectedData
    {
        private static readonly ProtectedField[] s_fields = [new("Venue.IMemento.Contact", FieldProtection.KeyRing, Searchable: false)];

        public string? Stored { get; private set; }

        public IReadOnlyList<ProtectedField> ProtectedFields => s_fields;

        public Guid RowId => rowId;

        public DataSubjectId? DataSubject => null;

        public byte[]? GetClear(int field) => Encoding.UTF8.GetBytes(SyntheticData.Email(1, "venue"));

        public void SetClear(int field, byte[]? value) => throw new NotSupportedException();

        public string? GetStored(int field) => Stored;

        public void SetStored(int field, string? value) => Stored = value;

        public string? GetHash(int field) => null;

        public void SetHash(int field, string? value) => throw new NotSupportedException();

        public void MarkErased() => throw new NotSupportedException();
    }

    // A context that keeps no subject keys and reaches its protected data class only through an internal set, as an app keeps its
    // implementations internal.
    private sealed class SecretsContext(DbContextOptions<SecretsContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        internal DbSet<LearnerData> Learners => Set<LearnerData>();
    }
}
