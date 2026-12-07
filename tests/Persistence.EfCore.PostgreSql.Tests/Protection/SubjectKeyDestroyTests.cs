using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Infrastructure.Cryptography;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// Destroying a subject's data key and the per-instance cache of unwrapped keys (05 §6, Per-subject keys; 09 §8; 11 §5 step 3; plan 0023,
// T25 and Q1). Each instance is a container of its own, built with ValidateOnBuild and ValidateScopes, so its cache is its own; the instances
// of a test share the database, the ring keys and one FakeTimeProvider, as the instances of a service share the database, the keys and time.
[Trait("Category", "Docker")]
public sealed class SubjectKeyDestroyTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly TimeSpan s_window = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly KeyValuePair<string, string?>[] _ringKeys = [.. KeyPurposes.All.SelectMany(purpose => new[]
    {
        KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
        KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "test"),
    })];

    [Fact]
    public async Task DestroyAsync_EvictsHereAndRecordsTheEvent()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var instance = Start(host);
        var subject = DataSubjectId.New();
        await instance.ResolveAsync(subject, _ct);
        var key = await instance.ResolveAsync(subject, _ct);

        await instance.DestroyAsync(subject, _ct);

        instance.Cache.TryGet(_tenant, subject, out _).Should().BeFalse();
        instance.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.CryptoSubjectKeyDestroyed)
            .Which.Should().Match<SecurityEvent>(e => e.Outcome == SecurityEventOutcome.Success && e.Tenant == _tenant);
        (await instance.ResolveAsync(subject, _ct)).Id.Should().NotBe(key.Id);
    }

    [Fact]
    public async Task Resolve_WithinCacheWindow_DoesNotQuery()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var instance = Start(host);
        var subject = DataSubjectId.New();
        await instance.ResolveAsync(subject, _ct);
        var key = await instance.ResolveAsync(subject, _ct);
        _time.Advance(s_window - TimeSpan.FromSeconds(1));
        using var counter = host.CountCommands();

        var cached = await instance.ResolveWithoutTransactionAsync(subject, _ct);

        counter.Commands.Should().BeEmpty();
        cached.Should().BeEquivalentTo(key);
    }

    [Fact]
    public async Task OtherInstance_AfterExpiry_SeesTheKeyDestroyed()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var other = Start(host);
        using var destroying = Start(host);
        var subject = DataSubjectId.New();
        await other.ResolveAsync(subject, _ct);
        var key = await other.ResolveAsync(subject, _ct);
        await destroying.DestroyAsync(subject, _ct);
        _time.Advance(s_window);

        var after = await other.ResolveAsync(subject, _ct);

        after.Id.Should().NotBe(key.Id);
        after.Key.Should().NotEqual(key.Key);
    }

    [Fact]
    public async Task DestroyAsync_OverwritesTheWrappedKey()
    {
        var host = await IsolationHost.CreateAsync(postgres, _ct);
        using var instance = Start(host);
        var subject = DataSubjectId.New();
        var key = await instance.ResolveAsync(subject, _ct);

        await instance.DestroyAsync(subject, _ct);

        var row = await instance.RowAsync(key.Id, _ct);
        row.WrappedKey.Should().BeEmpty();
        row.DestroyedAt.Should().Be(_time.GetUtcNow());
    }

    [Fact]
    public void Eviction_ZeroesTheBytes()
    {
        using var cache = new SubjectKeyCache<CourseContext>(Options.Create(new EncryptionOptions()), _time);
        var subject = DataSubjectId.New();
        var bytes = RandomNumberGenerator.GetBytes(32);
        cache.Add(_tenant, subject, new SubjectKey(Guid.CreateVersion7(), bytes));
        _time.Advance(s_window);

        var found = cache.TryGet(_tenant, subject, out _);

        found.Should().BeFalse();
        bytes.Should().OnlyContain(b => b == 0);
    }

    private Instance Start(IsolationHost host) => new(host.ConnectionString, _tenant, _ringKeys, _time);

    // One instance of a service with the course context, as an app registers it, for one tenant; also the instance's security event
    // recorder, which keeps what is recorded. Each operation runs in a scope of its own, as a request does.
    private sealed class Instance : IDisposable, ISecurityEventRecorder
    {
        private readonly ServiceProvider _services;
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public Instance(string connectionString, TenantId tenant, IEnumerable<KeyValuePair<string, string?>> ringKeys, TimeProvider time)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
            builder.Configuration.AddInMemoryCollection(ringKeys);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
            builder.Services.AddSingleton(time);
            builder.Services.AddSingleton<ISecurityEventRecorder>(this);
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<CourseContext>("courses");
            _services = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
            Tenant = tenant;
        }

        public TenantId Tenant { get; }

        public SubjectKeyCache<CourseContext> Cache => _services.GetRequiredService<SubjectKeyCache<CourseContext>>();

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);

        // Resolves the subject's key in a transaction of its own, which commits.
        public async Task<SubjectKey> ResolveAsync(DataSubjectId subject, CancellationToken ct)
        {
            var keys = await InTransactionAsync<SubjectKeyStore<CourseContext>, IReadOnlyDictionary<DataSubjectId, SubjectKey>>(
                store => store.ResolveAsync(Tenant, [subject], ct), ct).ConfigureAwait(true);
            return keys[subject];
        }

        // Resolves the subject's key in a scope of its own, outside a transaction, as a query does; the key exists already.
        public async Task<SubjectKey> ResolveWithoutTransactionAsync(DataSubjectId subject, CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            var keys = await scope.ServiceProvider.GetRequiredService<SubjectKeyStore<CourseContext>>()
                .ResolveAsync(Tenant, [subject], ct).ConfigureAwait(true);
            return keys[subject];
        }

        // Destroys the subject's key through ISubjectKeys in a transaction of its own, which commits.
        public async Task DestroyAsync(DataSubjectId subject, CancellationToken ct) => await InTransactionAsync(
            async (ISubjectKeys keys) =>
            {
                await keys.DestroyAsync(subject, ct).ConfigureAwait(true);
                return true;
            },
            ct).ConfigureAwait(true);

        // The key's row through the context, so through its query filter and the policy.
        public async Task<SubjectKeyRow> RowAsync(Guid id, CancellationToken ct)
        {
            using var scope = _services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CourseContext>().SubjectKeys.AsNoTracking()
                .SingleAsync(row => row.Id == id, ct).ConfigureAwait(true);
        }

        public void Dispose() => _services.Dispose();

        // Runs the work in a scope of its own and in a transaction of its context, through its execution strategy as the unit of work does,
        // and commits it.
        private async Task<T> InTransactionAsync<TService, T>(Func<TService, Task<T>> work, CancellationToken ct)
            where TService : notnull
        {
            using var scope = _services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
            var service = scope.ServiceProvider.GetRequiredService<TService>();
            return await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(true);
                await using var disposeTransaction = transaction.ConfigureAwait(true);
                var result = await work(service).ConfigureAwait(true);
                await transaction.CommitAsync(ct).ConfigureAwait(true);
                return result;
            }).ConfigureAwait(true);
        }
    }
}
