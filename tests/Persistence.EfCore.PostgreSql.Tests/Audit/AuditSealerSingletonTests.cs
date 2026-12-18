using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// With three instances exactly one seals, in lease mode and in advisory-lock mode, and another takes over after the holder stops (07 §4,
// amendment of 2026-12-17; §5 item 4; 05 §11, Pooling; plan 0033, T29). Each instance is a whole host of the test model on one database,
// with a writer of a tenant of its own; the hosts share one clock, as instances with synchronised clocks do. The sealer's run opens one
// standing elevation, so the instance that records elevation.started of reason audit-sealer is the one that seals.
[Trait("Category", "Docker")]
public sealed class AuditSealerSingletonTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IDisposable
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();
    private readonly TestClock _clock = new();
    private readonly List<Node> _nodes = [];
    private readonly List<Instance<CourseContext>> _writers = [];

    [Fact]
    public Task ThreeHosts_OneSealsInLeaseMode() => ThreeHosts_OneSealsAsync(direct: false);

    [Fact]
    public Task ThreeHosts_OneSealsInAdvisoryLockMode() => ThreeHosts_OneSealsAsync(direct: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HolderStops_AnotherTakesOverAndSeals(bool direct)
    {
        var connection = await NewDatabaseAsync();
        var nodes = ThreeNodes(connection, direct);
        await SaveAsync(nodes, "Before the start");
        await Task.WhenAll(nodes.Select(node => node.Host.StartAsync(_ct)));
        await Eventually.Async(() => SealedOnceAsync(nodes, 1), TimeSpan.FromSeconds(30), _ct);
        var holder = nodes.Single(node => node.Elevations == 1);
        var others = nodes.Where(node => node != holder).ToList();

        await holder.Host.StopAsync(_ct);
        await SaveAsync(others, "After the stop");
        await Eventually.Async(() => OneHoldsAsync(others), TimeSpan.FromSeconds(30), _ct);
        await Eventually.Async(() => SealedOnceAsync(others, 2), TimeSpan.FromSeconds(30), _ct);
        await Task.WhenAll(others.Select(node => node.Host.StopAsync(_ct)));

        (holder.Elevations, others.Sum(node => node.Elevations)).Should().Be((1, 1));
        await SealedOnceAsync([holder], 1);
        (await VerifyAsync(connection)).Should().BeTrue();
    }

    public void Dispose()
    {
        foreach (var node in _nodes)
        {
            node.Host.Dispose();
        }

        foreach (var writer in _writers)
        {
            writer.Dispose();
        }
    }

    private async Task ThreeHosts_OneSealsAsync(bool direct)
    {
        var connection = await NewDatabaseAsync().ConfigureAwait(true);
        var nodes = ThreeNodes(connection, direct);
        await SaveAsync(nodes, "Before the start").ConfigureAwait(true);

        await Task.WhenAll(nodes.Select(node => node.Host.StartAsync(_ct))).ConfigureAwait(true);
        await Eventually.Async(() => SealedOnceAsync(nodes, 1), TimeSpan.FromSeconds(30), _ct).ConfigureAwait(true);
        await SaveAsync(nodes, "After the start").ConfigureAwait(true);
        _clock.Advance(new AuditOptions().SealInterval);
        await Eventually.Async(() => SealedOnceAsync(nodes, 2), TimeSpan.FromSeconds(30), _ct).ConfigureAwait(true);
        await Task.WhenAll(nodes.Select(node => node.Host.StopAsync(_ct))).ConfigureAwait(true);

        nodes.Select(node => node.Elevations).Order().Should().Equal(0, 0, 1);
        (await VerifyAsync(connection).ConfigureAwait(true)).Should().BeTrue();
    }

    private async Task<string> NewDatabaseAsync() => (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;

    // Three hosts as a service builds them, with the advisory lock of the direct connection or else the lease lock of the test model, each
    // with a writer of a tenant of its own.
    private List<Node> ThreeNodes(string connection, bool direct)
    {
        for (var i = 0; i < 3; i++)
        {
            var recorder = new Recorder();
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection(
            [
                KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connection),
                KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", connection),
                KeyValuePair.Create("ConnectionStrings:courses-direct", direct ? connection : null),
            ]);
            builder.Configuration.AddInMemoryCollection(_keys);
            builder.Services.AddSingleton(_clock.TimeProvider);
            builder.Services.AddSingleton<ISecurityEventRecorder>(recorder);
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<CourseContext>("courses");
            var writer = new Instance<CourseContext>(connection, TenantId.New(), _keys, _clock.TimeProvider);
            _writers.Add(writer);
            _nodes.Add(new Node(builder.Build(), recorder, writer));
        }

        return [.. _nodes];
    }

    private Task SaveAsync(IEnumerable<Node> nodes, string title) => Task.WhenAll(nodes.Select(async node =>
    {
        var course = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(course);
        await node.Writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.Add(course);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }));

    // Asserts that each node's tenant has the given number of audit rows and that each is sealed once, in commit-safe order: by transaction
    // id, then by id as PostgreSQL orders uuids.
    private async Task SealedOnceAsync(IEnumerable<Node> nodes, int rows)
    {
        foreach (var node in nodes)
        {
            var audit = await node.Writer.ReadAsync(async (db, _) => (await db.AuditRows.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true))
                .OrderBy(row => row.XactId).ThenBy(row => row.Id.ToString("N"), StringComparer.Ordinal).Select(row => row.Id).ToList()).ConfigureAwait(true);
            var seals = await node.Writer.ReadAsync((db, _) => db.AuditSeals.AsNoTracking().OrderBy(seal => seal.Sequence).Select(seal => seal.AuditId)
                .ToListAsync(_ct)).ConfigureAwait(true);
            (audit.Count, seals).Should().BeEquivalentTo((rows, audit), options => options.WithStrictOrdering());
        }
    }

    // A refused instance asks for the lock again every five seconds of its clock, so the clock moves on each poll until one of them holds it;
    // no further, so that a lease taken is renewed before it could expire.
    private Task OneHoldsAsync(IReadOnlyList<Node> nodes)
    {
        if (nodes.Sum(node => node.Elevations) == 0)
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
        }

        nodes.Sum(node => node.Elevations).Should().Be(1);
        return Task.CompletedTask;
    }

    // Verifies every tenant's chain as the system principal, inside an elevation, as the verification job does.
    private async Task<bool> VerifyAsync(string connection)
    {
        using var verifier = new Instance<CourseContext>(
            connection,
            TenantId.New(),
            _keys,
            _clock.TimeProvider,
            services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-verify", TenantId.New())));
        using var scope = verifier.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-verify", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await scope.ServiceProvider.GetRequiredService<IAuditChainVerifier>().VerifyAsync(_ct).ConfigureAwait(true);
        }
    }

    private sealed record Node(IHost Host, Recorder Recorder, Instance<CourseContext> Writer)
    {
        public int Elevations => Recorder.Events.Count(e => e.Type == SecurityEventTypes.ElevationStarted && e.Reason == "audit-sealer");
    }

    private sealed class Recorder : ISecurityEventRecorder
    {
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);
    }
}
