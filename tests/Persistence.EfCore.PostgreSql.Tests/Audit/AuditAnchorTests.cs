using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The verifier hands each verified head to IAuditAnchor, whose default appends a row to yaf_audit_anchor and logs event 2008; an anchor the
// app registers replaces it; the chain still starts from the latest checkpoint, and an anchor is only checked against its seal (05 §7, §11
// audit 4; 12 §2; plan 0023, T48, the owner's decision of 2026-12-08). A snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a container of
// its own.
[Trait("Category", "Docker")]
[Control("S10")]
[Control("C-LG-2")]
public sealed class AuditAnchorTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task VerifyAsync_WritesEachHeadToTheTableAndTheLog()
    {
        var database = await NewDatabaseAsync();
        using var first = Writer(database, _first);
        using var second = Writer(database, _second);
        using var system = System(database);
        await SaveCourseAsync(first, "One");
        await SaveCourseAsync(first, "Two");
        await SaveCourseAsync(second, "Other tenant");
        await SealAsync(system);

        (await VerifyAsync(system)).Should().BeTrue();

        (await ElevatedAsync(system, services => Task.FromResult(services.GetRequiredService<IAuditAnchor>())))
            .Should().BeOfType<TableAuditAnchor>();
        var heads = await MigratorAsync(
            database,
            "SELECT s.tenant_id::text || '/' || s.sequence || '/' || s.hash FROM yaf_audit_seals s "
            + "WHERE s.sequence = (SELECT max(sequence) FROM yaf_audit_seals WHERE tenant_id = s.tenant_id)");
        var anchors = await MigratorAsync(database, "SELECT tenant_id::text || '/' || sequence || '/' || hash FROM yaf_audit_anchor");
        anchors.Should().HaveCount(2).And.BeEquivalentTo(heads);
        heads.Should().Contain(head => head.StartsWith($"{_first.Value}/2/", StringComparison.Ordinal));
        Logged(system).Select(record => $"{Value(record, "Tenant")}/{Value(record, "Sequence")}/{Value(record, "Hash")}")
            .Should().BeEquivalentTo(heads);
        Logged(system).Should().OnlyContain(record => record.Level == LogLevel.Information);
    }

    [Fact]
    public async Task AppRegisteredAnchor_ReplacesTheTable()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        var anchor = new RecordingAnchor();
        using var system = System(database, services => services.AddSingleton<IAuditAnchor>(anchor));
        await SaveCourseAsync(writer, "One");
        await SealAsync(system);

        (await VerifyAsync(system)).Should().BeTrue();

        anchor.Heads.Should().ContainSingle().Which.Should().Match<(TenantId Tenant, long Sequence, string Hash)>(
            head => head.Tenant == _first && head.Sequence == 1 && head.Hash.Length == 64);
        (await MigratorAsync(database, "SELECT count(*)::text FROM yaf_audit_anchor")).Should().Equal("0");
        Logged(system).Should().BeEmpty();
    }

    [Fact]
    public async Task AnchorRow_IsAppendOnly()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        await SaveCourseAsync(writer, "One");
        await SealAsync(system);
        await VerifyAsync(system);

        var update = () => RuntimeAsync(database, "UPDATE yaf_audit_anchor SET sequence = sequence + 1 RETURNING id::text");
        var delete = () => RuntimeAsync(database, "DELETE FROM yaf_audit_anchor RETURNING id::text");

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await RuntimeAsync(database, "SELECT count(*)::text FROM yaf_audit_anchor")).Should().Equal("1");
    }

    [Fact]
    public async Task LogLine_HoldsNoPersonalData()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        var learner = NewLearner(1);
        await writer.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(learner, _ct).AsTask(), _ct);
        await SealAsync(system);

        await VerifyAsync(system);

        var record = Logged(system).Should().ContainSingle().Subject;
        // The host's enrichment adds the service and the environment; the line itself has the tenant id, the sequence and the hash.
        record.StructuredState!.Select(pair => pair.Key).Should()
            .BeEquivalentTo("service.name", "deployment.environment", "Tenant", "Sequence", "Hash", "{OriginalFormat}");
        var (email, familyName, accommodation, recoveryCode, _) = Clear(learner);
        string[] personal = [email!, familyName, accommodation!, recoveryCode, learner.Id.Value.ToString()];
        personal.Should().AllSatisfy(value => record.Message.Should().NotContain(value));
    }

    [Fact]
    public async Task VerifyAsync_RowAlteredBeforeAnchor_RecordsChainBroken()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        await SaveCourseAsync(writer, "One");
        await SealAsync(system);
        await VerifyAsync(system);
        await SaveCourseAsync(writer, "Two");
        await SealAsync(system);

        // The row anchored at sequence 1 is altered, its seal left alone: the next run recomputes it, since only a checkpoint is a start.
        await MigratorAsync(database, "UPDATE yaf_audit SET origin = 'forged' WHERE tenant_id = $1 AND entity_id = "
            + "(SELECT entity_id FROM yaf_audit WHERE tenant_id = $1 ORDER BY xact_id, id LIMIT 1) RETURNING id::text");

        (await VerifyAsync(system)).Should().BeFalse();
        system.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken).Which.Tenant.Should().Be(_first);
        (await MigratorAsync(database, "SELECT sequence::text FROM yaf_audit_anchor")).Should().Equal("1");
    }

    [Fact]
    public async Task VerifyAsync_AnchorDifferingFromItsSeal_RecordsChainBroken()
    {
        var database = await NewDatabaseAsync();
        using var writer = Writer(database, _first);
        using var system = System(database);
        await SaveCourseAsync(writer, "One");
        await SealAsync(system);

        // An anchor whose hash is not the seal's at its sequence, as a rewritten chain leaves the anchored head: no start is taken from it.
        await RuntimeAsync(database, "INSERT INTO yaf_audit_anchor (id, tenant_id, sequence, hash, anchored_at) "
            + "VALUES (gen_random_uuid(), $1, 1, repeat('0', 64), now()) RETURNING id::text");

        (await VerifyAsync(system)).Should().BeFalse();
        system.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditChainBroken).Which.Tenant.Should().Be(_first);
    }

    private async Task<YafTestDatabase> NewDatabaseAsync()
        => await MigratedDatabase.CreateAsync(postgres, $"anchor_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);

    private Instance<CourseContext> Writer(YafTestDatabase database, TenantId tenant)
        => new(database.RuntimeConnectionString, tenant, _keys, new TestClock().TimeProvider);

    // A host whose scopes act as the system principal, as the verification job's do; it keeps its security events and its log.
    private Instance<CourseContext> System(YafTestDatabase database, Action<IServiceCollection>? configure = null) => new(
        database.RuntimeConnectionString,
        _first,
        _keys,
        new TestClock().TimeProvider,
        services =>
        {
            services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-verification", _first));
            services.AddLogging(logging => logging.AddFakeLogging());
            configure?.Invoke(services);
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

    // Runs the work in a scope of the host, inside a cross-tenant elevation, as the callers of the sealer and the verifier do.
    private async Task<T> ElevatedAsync<T>(Instance<CourseContext> host, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-verification", _ct)
            .ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope.ServiceProvider).ConfigureAwait(true);
        }
    }

    private Task<int> SealAsync(Instance<CourseContext> host)
        => ElevatedAsync(host, services => services.GetRequiredService<IAuditSealer>().SealAsync(_ct));

    private Task<bool> VerifyAsync(Instance<CourseContext> host)
        => ElevatedAsync(host, services => services.GetRequiredService<IAuditChainVerifier>().VerifyAsync(_ct));

    private static IReadOnlyList<FakeLogRecord> Logged(Instance<CourseContext> host)
    {
        using var scope = host.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<FakeLogCollector>().GetSnapshot()
            .Where(record => record.Id.Id == TelemetryCatalog.AuditChainHead)];
    }

    private static string? Value(FakeLogRecord record, string key) => record.StructuredState!.Single(pair => pair.Key == key).Value;

    // Runs the statement as the runtime login, in a transaction of the first tenant, with $1 the first tenant; returns the first column of
    // its rows.
    private Task<List<string>> RuntimeAsync(YafTestDatabase database, string statement)
        => RunAsync(database.RuntimeConnectionString, _first.Value.ToString(), bypass: false, statement);

    // Runs the statement as the migrator login, which owns the tables, with row-level security bypassed and $1 the first tenant; returns the
    // first column of its rows.
    private Task<List<string>> MigratorAsync(YafTestDatabase database, string statement)
        => RunAsync(database.MigratorConnectionString, string.Empty, bypass: true, statement);

    private async Task<List<string>> RunAsync(string connectionString, string tenants, bool bypass, string statement)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var settings = new NpgsqlCommand(
                    "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', $2, true)", connection, transaction)
                {
                    Parameters = { new() { Value = tenants }, new() { Value = bypass ? "on" : "off" } },
                };
                await using (settings.ConfigureAwait(true))
                {
                    await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                var rows = new List<string>();
                var command = new NpgsqlBatchCommand(statement);
                if (statement.Contains("$1", StringComparison.Ordinal))
                {
                    command.Parameters.Add(new() { Value = _first.Value });
                }

                var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { command } };
                await using (batch.ConfigureAwait(true))
                {
                    var reader = await batch.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                    await using (reader.ConfigureAwait(true))
                    {
                        while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                        {
                            rows.Add(reader.GetString(0));
                        }
                    }
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
                return rows;
            }
        }
    }

    private sealed class RecordingAnchor : IAuditAnchor
    {
        private readonly List<(TenantId Tenant, long Sequence, string Hash)> _heads = [];

        public IReadOnlyList<(TenantId Tenant, long Sequence, string Hash)> Heads => _heads;

        public Task AnchorAsync(TenantId tenant, long sequence, string hash, CancellationToken ct)
        {
            _heads.Add((tenant, sequence, hash));
            return Task.CompletedTask;
        }
    }
}
