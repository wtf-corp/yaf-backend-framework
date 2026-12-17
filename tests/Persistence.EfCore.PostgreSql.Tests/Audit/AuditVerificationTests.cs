using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The verifier recomputes each tenant's chain from its latest checkpoint, or from the start, and records the critical security event
// audit.chain_broken for a tenant whose chain does not hold (05 §7, §11 audit 4, 5; 09 §8; 12 §5; plan 0023, T47). The tables are altered
// as the migrator login, which owns them, past row-level security, as whoever can alter the tables would. A snapshot's xmin is held back by
// a transaction open anywhere on the server, so the class has a container of its own; the writers' clocks stand in January 2026, or in
// February for a row of the next month.
[Trait("Category", "Docker")]
[Control("S10")]
[Control("C-LG-2")]
public sealed class AuditVerificationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly DateOnly s_january = new(2026, 1, 1);
    private static readonly DateTimeOffset s_inFebruary = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task VerifyAsync_AlteredRow_RecordsChainBrokenForThatTenant()
    {
        var database = await NewDatabaseAsync();
        using var first = Writer(database, _first);
        using var second = Writer(database, _second);
        using var system = System(database);
        await SaveCourseAsync(first, "One");
        await SaveCourseAsync(first, "Two");
        await SaveCourseAsync(second, "Other tenant");
        await SealAsync(system);
        await MigratorAsync(
            database, "UPDATE yaf_audit SET origin = 'forged' WHERE id = (SELECT id FROM yaf_audit WHERE tenant_id = $1 LIMIT 1)", _first);
        using var verified = Collector(system, TelemetryCatalog.AuditChainVerifiedMetric);
        using var broken = Collector(system, TelemetryCatalog.AuditChainBrokenMetric);

        var intact = await VerifyAsync(system);

        intact.Should().BeFalse();
        system.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken)
            .Which.Should().Match<SecurityEvent>(e => e.Severity == SecurityEventSeverity.Critical && e.Tenant == _first);
        (Sum(verified), Sum(broken)).Should().Be((1L, 1L));
    }

    [Fact]
    public async Task VerifyAsync_IntactChains_CountsVerified()
    {
        var database = await NewDatabaseAsync();
        using var first = Writer(database, _first);
        using var second = Writer(database, _second);
        using var system = System(database);
        await SaveCourseAsync(first, "One");
        await SaveCourseAsync(second, "Two");
        await SealAsync(system);
        await SaveCourseAsync(first, "Three");
        await SealAsync(system);
        using var verified = Collector(system, TelemetryCatalog.AuditChainVerifiedMetric);
        using var broken = Collector(system, TelemetryCatalog.AuditChainBrokenMetric);

        var intact = await VerifyAsync(system);

        intact.Should().BeTrue();
        (Sum(verified), Sum(broken)).Should().Be((2L, 0L));
        system.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditChainBroken);
    }

    // Every tenant's chain is verified, and counted, before the first anchor is written (owner's decision of 2026-12-16 on #1746).
    [Fact]
    public async Task VerifyAsync_AnchorsOnlyAfterEveryTenantIsVerified()
    {
        var third = TenantId.New();
        var database = await NewDatabaseAsync();
        using var first = Writer(database, _first);
        using var second = Writer(database, _second);
        using var other = Writer(database, third);
        var anchor = new RecordingAnchor();
        using var system = System(database, anchor);
        await SaveCourseAsync(first, "One");
        await SaveCourseAsync(second, "Two");
        await SaveCourseAsync(other, "Three");
        await SealAsync(system);
        await MigratorAsync(database, "UPDATE yaf_audit SET origin = 'forged' WHERE tenant_id = $1", _second);
        using var verified = Collector(system, TelemetryCatalog.AuditChainVerifiedMetric);
        using var broken = Collector(system, TelemetryCatalog.AuditChainBrokenMetric);
        anchor.Counted = () => Sum(verified) + Sum(broken);

        var intact = await VerifyAsync(system);

        intact.Should().BeFalse();
        anchor.CountedAtFirstAnchor.Should().Be(3L);
        anchor.Tenants.Should().BeEquivalentTo([_first, third]);
    }

    [Fact]
    public async Task VerifyAsync_SealedRowRemoved_RecordsChainBroken()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        await SaveCourseAsync(writer, "Kept");
        await SaveCourseAsync(writer, "Removed");
        await SealAsync(system);
        await MigratorAsync(
            database, "DELETE FROM yaf_audit WHERE id = (SELECT id FROM yaf_audit WHERE tenant_id = $1 ORDER BY id DESC LIMIT 1)", _first);

        var intact = await VerifyAsync(system);

        intact.Should().BeFalse();
        system.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken).Which.Tenant.Should().Be(_first);
    }

    [Fact]
    public async Task VerifyAsync_BadCheckpointSignature_RecordsChainBroken()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        await SaveCourseAsync(writer, "Checkpointed");
        await CheckpointAsync(system, s_january);
        await MigratorAsync(database, "UPDATE yaf_audit_checkpoints SET row_count = row_count + 1 WHERE tenant_id = $1", _first);

        var intact = await VerifyAsync(system);

        intact.Should().BeFalse();
        system.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken).Which.Tenant.Should().Be(_first);
    }

    [Fact]
    public async Task VerifyAsync_StartsFromTheLatestCheckpoint()
    {
        var database = await NewDatabaseAsync();
        using var january = Writer(database, _first);
        using var february = Writer(database, _first, s_inFebruary);
        using var system = System(database);
        await SaveCourseAsync(january, "One");
        await SaveCourseAsync(january, "Two");
        await SealAsync(system);
        await SaveCourseAsync(february, "Three");
        await CheckpointAsync(system, s_january);

        // January's rows and seals are gone, as after the month's drop: the chain continues from the checkpoint at sequence 2.
        await MigratorAsync(
            database,
            "DELETE FROM yaf_audit_seals WHERE tenant_id = $1 AND occurred_at < TIMESTAMPTZ '2026-02-01 00:00:00+00'; "
            + "DELETE FROM yaf_audit WHERE tenant_id = $1 AND occurred_at < TIMESTAMPTZ '2026-02-01 00:00:00+00'",
            _first);
        using var verified = Collector(system, TelemetryCatalog.AuditChainVerifiedMetric);

        var intact = await VerifyAsync(system);

        intact.Should().BeTrue();
        Sum(verified).Should().Be(1L);
        system.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditChainBroken);
    }

    [Fact]
    public async Task VerifyAsync_AfterSubjectKeyDestroyed_StillVerifies()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        var learner = NewLearner(1);
        await writer.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await SealAsync(system);
        await writer.SaveAsync((db, _) => db.GetService<ISubjectKeys>().DestroyAsync(DataSubjectId.From(learner.Id.Value), _ct), _ct);
        await SealAsync(system);

        var intact = await VerifyAsync(system);

        intact.Should().BeTrue();
        system.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditChainBroken);
    }

    private async Task<YafTestDatabase> NewDatabaseAsync()
        => await MigratedDatabase.CreateAsync(postgres, $"verification_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);

    private Instance<CourseContext> Writer(YafTestDatabase database, TenantId tenant, DateTimeOffset? now = null)
        => new(database.RuntimeConnectionString, tenant, _keys, (now is { } start ? new TestClock(start) : new TestClock()).TimeProvider);

    // A host whose scopes act as the system principal, as the sealer's, the partition maintenance's and the verification job's do; it keeps
    // the security events recorded in it. An anchor given replaces the default one.
    private Instance<CourseContext> System(YafTestDatabase database, IAuditAnchor? anchor = null) => new(
        database.RuntimeConnectionString,
        _first,
        _keys,
        new TestClock().TimeProvider,
        services =>
        {
            services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("partition-maintenance", _first));
            if (anchor is not null)
            {
                services.AddSingleton(anchor);
            }
        });

    private async Task SaveCourseAsync(Instance<CourseContext> writer, string title)
    {
        var course = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(course);
        await writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.Add(course);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }

    // Runs the work in a scope of the host, inside a cross-tenant elevation, as the callers of the sealer, the checkpoints and the verifier do.
    private async Task<T> ElevatedAsync<T>(Instance<CourseContext> host, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("partition-maintenance", _ct)
            .ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope.ServiceProvider).ConfigureAwait(true);
        }
    }

    private Task<int> SealAsync(Instance<CourseContext> host)
        => ElevatedAsync(host, services => services.GetRequiredService<IAuditSealer>().SealAsync(_ct));

    private Task<bool> CheckpointAsync(Instance<CourseContext> host, DateOnly month) => ElevatedAsync(host, async services =>
    {
        await services.GetRequiredService<IAuditCheckpoints>().WriteAsync(month, _ct).ConfigureAwait(true);
        return true;
    });

    private Task<bool> VerifyAsync(Instance<CourseContext> host)
        => ElevatedAsync(host, services => services.GetRequiredService<IAuditChainVerifier>().VerifyAsync(_ct));

    private static MetricCollector<long> Collector(Instance<CourseContext> host, string instrument)
    {
        using var scope = host.CreateScope();
        return new MetricCollector<long>(scope.ServiceProvider.GetRequiredService<IMeterFactory>(), TelemetryCatalog.PersistenceEfCoreSource, instrument);
    }

    private static long Sum(MetricCollector<long> collector) => collector.GetMeasurementSnapshot().Sum(measurement => measurement.Value);

    // Runs the statements as the migrator login, which owns the tables, with row-level security bypassed, in one transaction; $1 is the tenant.
    private async Task MigratorAsync(YafTestDatabase database, string statements, TenantId tenant)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var batch = new NpgsqlBatch(connection, transaction)
                {
                    BatchCommands = { new("SELECT set_config('yaf.tenant_ids', '', true), set_config('yaf.bypass_rls', 'on', true)") },
                };
                foreach (var statement in statements.Split("; "))
                {
                    batch.BatchCommands.Add(new(statement) { Parameters = { new() { Value = tenant.Value } } });
                }

                await using (batch.ConfigureAwait(true))
                {
                    await batch.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // Notes the tenants it is given, and what Counted returns at its first call.
    private sealed class RecordingAnchor : IAuditAnchor
    {
        private readonly List<TenantId> _tenants = [];

        public Func<long> Counted { get; set; } = () => 0;

        public long? CountedAtFirstAnchor { get; private set; }

        public IReadOnlyList<TenantId> Tenants => _tenants;

        public Task AnchorAsync(TenantId tenant, long sequence, string hash, CancellationToken ct)
        {
            CountedAtFirstAnchor ??= Counted();
            _tenants.Add(tenant);
            return Task.CompletedTask;
        }
    }
}
