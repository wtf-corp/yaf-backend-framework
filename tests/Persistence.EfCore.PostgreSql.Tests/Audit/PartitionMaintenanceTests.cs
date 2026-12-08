using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// An expired month of yaf_audit is dropped by the maintenance role only after its checkpoints, and verification continues from them (05 §7,
// Retention by partition; §11 audit 8; 11 §4; plan 0023, T49, Q3, Q6). DropExpiredAsync writes the checkpoints on the runtime connection in
// the system principal's standing elevation, which it begins and ends itself, then calls yaf_drop_month on the maintenance connection. The
// writers' clocks stand in January 2026, or in February for a row of the next month; the database's clock decides what is past. A
// snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a container of its own.
[Trait("Category", "Docker")]
[Control("S5")]
[Control("C-LG-2")]
public sealed class PartitionMaintenanceTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string MaintenanceKey = "ConnectionStrings:courses-maintenance";
    private const string Reason = "partition-maintenance";
    private static readonly DateOnly s_january = new(2026, 1, 1);
    private static readonly DateTimeOffset s_inFebruary = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task DropExpiredAsync_WithoutCheckpoint_IsRefusedByTheDatabase()
    {
        var database = await NewDatabaseAsync();
        await SaveCoursesOfTwoTenantsAsync(database);
        using var system = System(database);
        await ElevatedAsync(system, services => services.GetRequiredService<IAuditSealer>().SealAsync(_ct));
        using var maintenance = Maintenance(database, services => services.Replace(ServiceDescriptor.Scoped<IAuditCheckpoints>(_ => new NoCheckpoints())));

        var thrown = await Record.ExceptionAsync(() => DropExpiredAsync(maintenance, s_january));

        thrown.Should().BeOfType<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.ObjectNotInPrerequisiteState);
        (await MigratorAsync(database, "SELECT count(*)::text FROM yaf_audit")).Should().Equal("2");
    }

    [Fact]
    public async Task DropExpiredAsync_AfterCheckpoints_DropsTheMonthAndRecordsTheEvent()
    {
        var database = await NewDatabaseAsync();
        await SaveCoursesOfTwoTenantsAsync(database);
        using var maintenance = Maintenance(database);

        await DropExpiredAsync(maintenance, s_january);

        (await MigratorAsync(database, "SELECT coalesce(to_regclass('yaf_audit_y2026m01')::text, '-') || ' ' || "
            + "coalesce(to_regclass('yaf_audit_seals_y2026m01')::text, '-') || ' ' || to_regclass('yaf_audit_y2026m02')::text"))
            .Should().Equal("- - yaf_audit_y2026m02");
        (await MigratorAsync(database, "SELECT count(*)::text FROM yaf_audit_checkpoints")).Should().Equal("2");
        maintenance.Events.Should().ContainSingle(e => e.Type == SecurityEventTypes.AuditPartitionDropped)
            .Which.Resource.Should().Be("yaf_audit_y2026m01");
    }

    [Fact]
    public async Task VerifyAsync_AfterDrop_ContinuesFromTheCheckpoint()
    {
        var database = await NewDatabaseAsync();
        using var january = Writer(database, _first);
        using var february = Writer(database, _first, s_inFebruary);
        using var system = System(database);
        using var maintenance = Maintenance(database);
        await SaveCourseAsync(january, "One");
        await SaveCourseAsync(january, "Two");
        await SaveCourseAsync(february, "Three");
        await DropExpiredAsync(maintenance, s_january);

        var intact = await ElevatedAsync(system, services => services.GetRequiredService<IAuditChainVerifier>().VerifyAsync(_ct));

        intact.Should().BeTrue();
        (await MigratorAsync(database, "SELECT sequence::text FROM yaf_audit_anchor")).Should().Equal("3");
        system.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditChainBroken);
    }

    [Fact]
    public async Task DropExpiredAsync_CurrentMonth_IsRefused()
    {
        var database = await NewDatabaseAsync();
        var now = TimeProvider.System.GetUtcNow();
        using var maintenance = Maintenance(database);

        var thrown = await Record.ExceptionAsync(() => DropExpiredAsync(maintenance, new DateOnly(now.Year, now.Month, 1)));

        thrown.Should().BeOfType<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.InvalidParameterValue);
        maintenance.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditPartitionDropped);
    }

    [Fact]
    [Control("S7")]
    public async Task DropExpiredAsync_RecordsOneElevationWithReasonPartitionMaintenance()
    {
        var database = await NewDatabaseAsync();
        await SaveCoursesOfTwoTenantsAsync(database);
        using var maintenance = Maintenance(database);
        using var caller = maintenance.CreateScope();

        await caller.ServiceProvider.GetRequiredService<IPartitionMaintenance>().DropExpiredAsync(s_january, _ct);

        maintenance.Events.Select(e => (e.Type, e.Reason))
            .Should().Equal(
                (SecurityEventTypes.ElevationStarted, Reason),
                (SecurityEventTypes.AuditPartitionDropped, null),
                (SecurityEventTypes.ElevationEnded, Reason));
        var context = () => caller.ServiceProvider.GetRequiredService<IExecutionContextAccessor>().Current;
        context.Should().Throw<MissingExecutionContextException>();
    }

    [Fact]
    public async Task NoMaintenanceConnection_FailsNamingTheKey()
    {
        using var maintenance = new Instance<CourseContext>(
            "Host=localhost;Database=none", _first, _keys, new TestClock().TimeProvider, AsBackground);

        var thrown = await Record.ExceptionAsync(() => DropExpiredAsync(maintenance, s_january));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain(MaintenanceKey);
        maintenance.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task DropExpiredAsync_WritesCheckpointsAsRuntimeAndDropsAsMaintenance()
    {
        var database = await NewDatabaseAsync();
        await SaveCoursesOfTwoTenantsAsync(database);
        using var maintenance = Maintenance(database);
        await AdministratorAsync(
            database,
            "CREATE TABLE public.yaf_test_actors (what text, session_role text, acting_role text)",
            "GRANT INSERT ON public.yaf_test_actors TO PUBLIC",
            """
            CREATE FUNCTION public.yaf_test_checkpoint() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                INSERT INTO public.yaf_test_actors VALUES ('checkpoint', session_user, current_user);
                RETURN NULL;
            END $$
            """,
            "CREATE TRIGGER yaf_test_checkpoint AFTER INSERT ON public.yaf_audit_checkpoints FOR EACH ROW EXECUTE FUNCTION public.yaf_test_checkpoint()",
            """
            CREATE FUNCTION public.yaf_test_drop() RETURNS event_trigger LANGUAGE plpgsql AS $$
            BEGIN
                INSERT INTO public.yaf_test_actors SELECT 'drop ' || object_identity, session_user, current_user
                    FROM pg_event_trigger_dropped_objects() WHERE object_type = 'table';
            END $$
            """,
            "CREATE EVENT TRIGGER yaf_test_drop ON sql_drop EXECUTE FUNCTION public.yaf_test_drop()");

        await DropExpiredAsync(maintenance, s_january);

        var runtime = database.RuntimeRole;
        var migrator = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Username;
        (await AdministratorAsync(database, "SELECT what || ' ' || session_role || ' ' || acting_role FROM public.yaf_test_actors"))
            .Should().BeEquivalentTo(
                $"checkpoint {runtime} {runtime}",
                $"checkpoint {runtime} {runtime}",
                $"drop public.yaf_audit_y2026m01 {database.MaintenanceRole} {migrator}",
                $"drop public.yaf_audit_seals_y2026m01 {database.MaintenanceRole} {migrator}");
    }

    [Fact]
    public async Task DropExpiredAsync_EventTableMonth_IsRefusedUntilM10()
    {
        var database = await NewDatabaseAsync();

        var thrown = await Record.ExceptionAsync(
            () => MaintenanceAsync(database, "SELECT yaf_drop_month('yaf_security_events', DATE '2026-01-01')::text"));

        thrown.Should().BeOfType<PostgresException>().Which.SqlState.Should().Be(PostgresErrorCodes.InvalidParameterValue);
        (await MigratorAsync(database, "SELECT to_regclass('yaf_security_events_y2026m01')::text")).Should().Equal("yaf_security_events_y2026m01");
    }

    [Fact]
    [Control("S7")]
    public async Task MaintenanceSession_AfterDrop_HasNoBypassSetting()
    {
        var database = await NewDatabaseAsync();
        await SaveCoursesOfTwoTenantsAsync(database);
        using var system = System(database);
        await ElevatedAsync(system, async services =>
        {
            await services.GetRequiredService<IAuditCheckpoints>().WriteAsync(s_january, _ct).ConfigureAwait(true);
            return 0;
        });

        var setting = await MaintenanceAsync(
            database,
            "SELECT yaf_drop_month('yaf_audit', DATE '2026-01-01')::text",
            "SELECT coalesce(current_setting('yaf.bypass_rls', true), '') || '/' || coalesce(to_regclass('yaf_audit_y2026m01')::text, '-')");

        setting.Should().Equal("/-");
    }

    // A database with the two logins and the maintenance role, migrated by the migrator of AddYafPostgres, which grants both roles.
    private async Task<YafTestDatabase> NewDatabaseAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"partitions_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        using var host = Writer(database, _first);
        using var scope = host.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
        return database;
    }

    private KeyValuePair<string, string?>[] Settings(YafTestDatabase database) =>
    [
        .. _keys,
        KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
        KeyValuePair.Create<string, string?>(MaintenanceKey, database.MaintenanceConnectionString),
        KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
        KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Maintenance", database.MaintenanceRole),
    ];

    private Instance<CourseContext> Writer(YafTestDatabase database, TenantId tenant, DateTimeOffset? at = null)
        => new(database.RuntimeConnectionString, tenant, Settings(database), new TestClock(at ?? new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TimeProvider);

    // A host whose scopes act as the system principal, as the sealer's and the verifier's callers do.
    private Instance<CourseContext> System(YafTestDatabase database) => new(
        database.RuntimeConnectionString,
        _first,
        Settings(database),
        new TestClock().TimeProvider,
        services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-verification", _first)));

    // A background host: its scopes get an execution context only from the entry point that begins one.
    private Instance<CourseContext> Maintenance(YafTestDatabase database, Action<IServiceCollection>? configure = null) => new(
        database.RuntimeConnectionString,
        _first,
        Settings(database),
        new TestClock().TimeProvider,
        services =>
        {
            AsBackground(services);
            configure?.Invoke(services);
        });

    private static void AsBackground(IServiceCollection services)
    {
        var scope = services.Single(descriptor => descriptor.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
        services.RemoveAll<IExecutionContextAccessor>();
        services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
    }

    private async Task DropExpiredAsync(Instance<CourseContext> host, DateOnly month)
    {
        using var scope = host.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPartitionMaintenance>().DropExpiredAsync(month, _ct).ConfigureAwait(true);
    }

    private async Task SaveCoursesOfTwoTenantsAsync(YafTestDatabase database)
    {
        using var first = Writer(database, _first);
        using var second = Writer(database, _second);
        await SaveCourseAsync(first, "First").ConfigureAwait(true);
        await SaveCourseAsync(second, "Second").ConfigureAwait(true);
    }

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

    // Runs the work in a scope of the host, inside a cross-tenant elevation.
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

    // As the migrator login, which owns the tables, with row-level security bypassed.
    private Task<List<string>> MigratorAsync(YafTestDatabase database, string statement)
        => RunAsync(database.MigratorConnectionString, bypass: true, statement);

    // As the maintenance login, without any setting, the statements in one transaction; the first column of the last one's rows.
    private Task<List<string>> MaintenanceAsync(YafTestDatabase database, params string[] statements)
        => RunAsync(database.MaintenanceConnectionString!, bypass: false, statements);

    // As the container's superuser, in the test database.
    private Task<List<string>> AdministratorAsync(YafTestDatabase database, params string[] statements)
        => RunAsync(
            new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
            {
                Database = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Database,
            }.ConnectionString,
            bypass: false,
            statements);

    private async Task<List<string>> RunAsync(string connectionString, bool bypass, params string[] statements)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var rows = new List<string>();
                foreach (var statement in bypass ? statements.Prepend("SELECT set_config('yaf.bypass_rls', 'on', true)") : statements)
                {
                    rows.Clear();
                    var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand(statement) } };
                    await using (batch.ConfigureAwait(true))
                    {
                        var reader = await batch.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                        await using (reader.ConfigureAwait(true))
                        {
                            while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                            {
                                rows.Add(await reader.IsDBNullAsync(0, _ct).ConfigureAwait(true) ? string.Empty : reader.GetString(0));
                            }
                        }
                    }
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
                return rows;
            }
        }
    }

    // Writes no checkpoint, so that only the database stands between the drop and the month.
    private sealed class NoCheckpoints : IAuditCheckpoints
    {
        public Task WriteAsync(DateOnly month, CancellationToken ct) => Task.CompletedTask;
    }
}
