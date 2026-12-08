using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// The per-subject data keys of yaf_subject_keys, wrapped by the key ring's encryption purpose (05 §6, Per-subject keys; 09 §6; plan 0023,
// T24 and Q7). Each test runs as the runtime role, under row-level security, in a database of its own; its scopes share one set of ring
// keys, generated in the test, as the instances of a service do.
[Trait("Category", "Docker")]
public sealed class SubjectKeyStoreTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _ringKeys = [.. KeyPurposes.All.SelectMany(purpose => new[]
    {
        KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "test"),
    })];

    [Fact]
    public async Task ResolveAsync_TenSubjects_OneQueryAndCreatesTheMissing()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var subjects = Enumerable.Range(0, 10).Select(_ => DataSubjectId.New()).ToArray();
        var existing = await ResolveAndCommitAsync(host, _tenant, subjects[..4]);
        using var scope = Open(host, _tenant);
        using var counter = host.CountCommands();

        var keys = await scope.InTransactionAsync(() => scope.Store.ResolveAsync(_tenant, subjects, _ct), commit: true, _ct);

        counter.Commands.Where(text => text.Contains("yaf_subject_keys", StringComparison.Ordinal)).Should().HaveCount(3);
        counter.Commands.Where(text => text.Contains("INSERT", StringComparison.Ordinal)).Should().ContainSingle();
        keys.Keys.Should().BeEquivalentTo(subjects);
        keys.Values.Should().AllSatisfy(key => key.Key.Should().HaveCount(32));
        keys.Where(pair => existing.ContainsKey(pair.Key)).Should().BeEquivalentTo(existing);
        (await CountKeysAsync(host, _tenant)).Should().Be(10);
    }

    [Fact]
    public async Task ResolveAsync_AllExisting_OneQuery()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var subjects = Enumerable.Range(0, 10).Select(_ => DataSubjectId.New()).ToArray();
        var existing = await ResolveAndCommitAsync(host, _tenant, subjects);
        using var scope = Open(host, _tenant);
        using var counter = host.CountCommands();

        var keys = await scope.Store.ResolveAsync(_tenant, subjects, _ct);

        counter.Commands.Should().ContainSingle();
        keys.Should().BeEquivalentTo(existing);
    }

    [Fact]
    public async Task ResolveAsync_Rollback_LeavesNoKey()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var scope = Open(host, _tenant);

        var keys = await scope.InTransactionAsync(() => scope.Store.ResolveAsync(_tenant, [DataSubjectId.New()], _ct), commit: false, _ct);

        keys.Should().ContainSingle();
        (await CountKeysAsync(host, _tenant)).Should().Be(0);
    }

    [Fact]
    public async Task WrappedKey_IsNotTheDataKey()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var subject = DataSubjectId.New();
        var key = (await ResolveAndCommitAsync(host, _tenant, [subject]))[subject];
        using var scope = Open(host, _tenant);

        var row = await scope.Context.SubjectKeys.AsNoTracking().SingleAsync(_ct);

        row.Id.Should().Be(key.Id);
        row.SubjectId.Should().Be(subject.Value);
        row.WrappedKey.Should().StartWith("yaf1:test:")
            .And.NotContain(Convert.ToBase64String(key.Key))
            .And.NotContain(Base64Url.EncodeToString(key.Key));
    }

    [Fact]
    public async Task WrappedKey_CopiedToAnotherSubject_FailsToUnwrap()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var (first, second) = (DataSubjectId.New(), DataSubjectId.New());
        await ResolveAndCommitAsync(host, _tenant, [first, second]);
        using (var scope = Open(host, _tenant))
        {
            var rows = await scope.Context.SubjectKeys.ToDictionaryAsync(row => row.SubjectId, _ct);
            rows[second.Value].WrappedKey = rows[first.Value].WrappedKey;
            await scope.Context.SaveChangesAsync(_ct);
        }

        using var reader = Open(host, _tenant);

        var resolve = () => reader.Store.ResolveAsync(_tenant, [first, second], _ct);

        await resolve.Should().ThrowAsync<CryptographicException>();
    }

    [Fact]
    public async Task OtherTenantsKey_IsInvisible()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var subject = DataSubjectId.New();
        var other = TenantId.New();
        var otherKey = (await ResolveAndCommitAsync(host, other, [subject]))[subject];

        var key = (await ResolveAndCommitAsync(host, _tenant, [subject]))[subject];

        key.Id.Should().NotBe(otherKey.Id);
        key.Key.Should().NotEqual(otherKey.Key);
        (await CountRowsAsync(host, _tenant)).Should().Be(1);
    }

    [Fact]
    public async Task ResolveAsync_UnwrapThrows_ZeroesTheGatheredKeys()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        DataSubjectId[] subjects = [DataSubjectId.New(), DataSubjectId.New()];
        await ResolveAndCommitAsync(host, _tenant, subjects);
        using var scope = Open(host, _tenant);
        var ring = new RecordingKeyRing(scope.Ring, failOnUnwrap: 2);

        var resolve = () => scope.StoreWith(ring).ResolveAsync(_tenant, subjects, _ct);

        await resolve.Should().ThrowExactlyAsync<CryptographicException>();
        ring.Unwrapped.Should().ContainSingle().Which.Should().HaveCount(32);
        ring.Unwrapped[0].All(b => b == 0).Should().BeTrue("the key unwrapped before the failure is zeroed; its bytes are not printed");
    }

    [Fact]
    public async Task ResolveAsync_InsertFails_ZeroesTheGatheredKeys()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        var stored = DataSubjectId.New();
        await ResolveAndCommitAsync(host, _tenant, [stored]);
        using var scope = Open(host, _tenant);
        var ring = new RecordingKeyRing(scope.Ring, failOnUnwrap: 0);

        // Outside a transaction a command is read-only, so the insert of the second subject's key fails.
        var resolve = () => scope.StoreWith(ring).ResolveAsync(_tenant, [stored, DataSubjectId.New()], _ct);

        (await resolve.Should().ThrowExactlyAsync<PostgresException>()).Which.SqlState.Should()
            .Be(PostgresErrorCodes.ReadOnlySqlTransaction);
        ring.Unwrapped.Should().ContainSingle().Which.Should().HaveCount(32);
        ring.Unwrapped[0].All(b => b == 0).Should().BeTrue("the key unwrapped before the failed insert is zeroed; its bytes are not printed");
    }

    private Scope Open(IsolationHost host, TenantId tenant) => new(host.ConnectionString, tenant, _ringKeys);

    // Resolves the subjects' keys for the tenant in a transaction of their own, which commits.
    private async Task<IReadOnlyDictionary<DataSubjectId, SubjectKey>> ResolveAndCommitAsync(
        IsolationHost host, TenantId tenant, IReadOnlyCollection<DataSubjectId> subjects)
    {
        using var scope = Open(host, tenant);
        return await scope.InTransactionAsync(() => scope.Store.ResolveAsync(tenant, subjects, _ct), commit: true, _ct).ConfigureAwait(true);
    }

    // The tenant's keys through the context, so through its query filter and the policy.
    private async Task<int> CountKeysAsync(IsolationHost host, TenantId tenant)
    {
        using var scope = Open(host, tenant);
        return await scope.Context.SubjectKeys.CountAsync(_ct).ConfigureAwait(true);
    }

    // Every row of the table a raw query of the tenant's scope sees, past the query filter, so only the policy limits it.
    private async Task<long> CountRowsAsync(IsolationHost host, TenantId tenant)
    {
        using var scope = Open(host, tenant);
        var counts = await scope.Context.Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM yaf_subject_keys")
            .ToListAsync(_ct).ConfigureAwait(true);
        return counts.Single();
    }

    // The course context and its subject key store registered as an app registers them, for one tenant, as the runtime role.
    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(string connectionString, TenantId tenant, IEnumerable<KeyValuePair<string, string?>> ringKeys)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
            builder.Configuration.AddInMemoryCollection(ringKeys);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<CourseContext>("courses");
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = _scope.ServiceProvider.GetRequiredService<CourseContext>();
            Store = _scope.ServiceProvider.GetRequiredService<SubjectKeyStore<CourseContext>>();
        }

        public CourseContext Context { get; }

        public SubjectKeyStore<CourseContext> Store { get; }

        public IKeyRing Ring => _scope.ServiceProvider.GetRequiredService<IKeyRing>();

        // A subject key store of the scope on its context, with the key ring given.
        public SubjectKeyStore<CourseContext> StoreWith(IKeyRing ring) => new(
            Context, ring, _scope.ServiceProvider.GetRequiredService<SubjectKeyCache<CourseContext>>(),
            _scope.ServiceProvider.GetRequiredService<ISecurityEventRecorder>(), _scope.ServiceProvider.GetRequiredService<TimeProvider>());

        // Runs the work in a transaction of the context, through its execution strategy as the unit of work does, and commits it or rolls it
        // back.
        public Task<T> InTransactionAsync<T>(Func<Task<T>> work, bool commit, CancellationToken ct)
            => Context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await Context.Database.BeginTransactionAsync(ct).ConfigureAwait(true);
                await using var disposeTransaction = transaction.ConfigureAwait(true);
                var result = await work().ConfigureAwait(true);
                await (commit ? transaction.CommitAsync(ct) : transaction.RollbackAsync(ct)).ConfigureAwait(true);
                return result;
            });

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }

    // The key ring, except that it keeps each key it unwraps and fails on the unwrap with the number given (0: never).
    private sealed class RecordingKeyRing(IKeyRing ring, int failOnUnwrap) : IKeyRing
    {
        public List<byte[]> Unwrapped { get; } = [];

        public string CurrentKeyId(string purpose) => ring.CurrentKeyId(purpose);

        public IReadOnlyList<string> KeyIds(string purpose) => ring.KeyIds(purpose);

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
            => ring.Protect(purpose, plaintext, associatedData);

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData)
        {
            if (Unwrapped.Count + 1 == failOnUnwrap)
            {
                throw new CryptographicException("The key does not unwrap (test).");
            }

            var key = ring.Unprotect(purpose, value, associatedData);
            Unwrapped.Add(key);
            return key;
        }

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data) => ring.Hmac(purpose, keyId, data);
    }
}
