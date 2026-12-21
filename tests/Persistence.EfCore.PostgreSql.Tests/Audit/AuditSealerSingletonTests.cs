using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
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
// standing elevation, so the instance that records elevation.started of reason audit-sealer is the one that seals. The elevations are counted
// before the hosts stop: a refused host that asks for the lock between the holder's stop and its own takes the lock and seals, a correct
// hand-over (#2036). That no two runs overlap is read from the order of all hosts' elevations, to their end.
[Trait("Category", "Docker")]
public sealed class AuditSealerSingletonTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>, IDisposable
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();
    private readonly TestClock _clock = new();
    private readonly List<Node> _nodes = [];
    private readonly List<Instance<CourseContext>> _writers = [];
    private readonly ConcurrentQueue<string> _order = new();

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

        await StopAsync(holder);
        await SaveAsync(others, "After the stop");
        await Eventually.Async(() => OneHoldsAsync(others), TimeSpan.FromSeconds(30), _ct);
        await Eventually.Async(() => SealedOnceAsync(others, 2), TimeSpan.FromSeconds(30), _ct);
        var takenOver = others.Sum(node => node.Elevations);
        await Task.WhenAll(others.Select(StopAsync));

        (holder.Elevations, takenOver).Should().Be((1, 1), "of the order {0}", string.Join(", ", _order));
        Overlapping().Should().BeEmpty("of the order {0}", string.Join(", ", _order));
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
        var elevations = nodes.Select(node => node.Elevations).Order().ToList();
        await Task.WhenAll(nodes.Select(StopAsync)).ConfigureAwait(true);

        elevations.Should().Equal([0, 0, 1], "of the order {0}", string.Join(", ", _order));
        Overlapping().Should().BeEmpty("of the order {0}", string.Join(", ", _order));
        (await VerifyAsync(connection).ConfigureAwait(true)).Should().BeTrue();
    }

    private async Task<string> NewDatabaseAsync() => (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;

    // Three hosts as a service builds them, with the advisory lock of the direct connection or else the lease lock of the test model, each
    // with a writer of a tenant of its own.
    private List<Node> ThreeNodes(string connection, bool direct)
    {
        for (var i = 0; i < 3; i++)
        {
            var recorder = new Recorder($"h{i}", _order);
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
            builder.Services.AddSingleton<ILoggerProvider>(_ => new OrderLogger(recorder.Name, _order));
            builder.Services.AddYafApplication(_ => { });
            builder.AddYafPostgres<CourseContext>("courses");
            var writer = new Instance<CourseContext>(connection, TenantId.New(), _keys, _clock.TimeProvider);
            _writers.Add(writer);
            _nodes.Add(new Node(builder.Build(), recorder, writer));
        }

        return [.. _nodes];
    }

    private Task StopAsync(Node node)
    {
        _order.Enqueue($"{node.Recorder.Name} stop");
        return node.Host.StopAsync(_ct);
    }

    // The elevations of the sealer that started while one of another host was open: two runs at once.
    private List<string> Overlapping()
    {
        var open = new HashSet<string>();
        var overlapping = new List<string>();
        foreach (var step in _order.Select(step => step.Split(' ')))
        {
            if (step[1] == SecurityEventTypes.ElevationStarted && open.Count > 0)
            {
                overlapping.Add(step[0]);
            }

            _ = step[1] switch
            {
                SecurityEventTypes.ElevationStarted => open.Add(step[0]),
                SecurityEventTypes.ElevationEnded => open.Remove(step[0]),
                _ => false,
            };
        }

        return overlapping;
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

    // Records the host's security events, and adds each start and end of the sealer's elevation to the order of all hosts.
    private sealed class Recorder(string name, ConcurrentQueue<string> order) : ISecurityEventRecorder
    {
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public string Name => name;

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent)
        {
            if (securityEvent.Reason == "audit-sealer")
            {
                order.Enqueue($"{name} {securityEvent.Type}");
            }

            _events.Enqueue(securityEvent);
        }
    }

    // Adds to the order of all hosts each log of a host's worker host taking (5022) or losing (5024) its lock, or failing (5023).
    private sealed class OrderLogger(string name, ConcurrentQueue<string> order) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id is TelemetryCatalog.SingletonWorkerStarted or TelemetryCatalog.SingletonWorkerLockLost or TelemetryCatalog.SingletonWorkerFailed)
            {
                order.Enqueue($"{name} {eventId.Id}");
            }
        }

        public void Dispose()
        {
        }
    }
}
