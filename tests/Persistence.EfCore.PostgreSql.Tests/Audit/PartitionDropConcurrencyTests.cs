using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// A month of yaf_audit is dropped while a reader of the trail runs, and neither is aborted with 40P01 (05 §7, Retention by partition; plan
// 0024, T1, research §1). Each test holds ACCESS SHARE on a parent in a transaction as the runtime login, starts the drop, waits until
// pg_locks shows it waiting, and lets the reader go on. The execution strategy retries the verifier's statements on a deadlock, so its
// host's logs are searched for one. Held locks are seen by every test of the server, so the class has a container of its own.
[Trait("Category", "Docker")]
public sealed class PartitionDropConcurrencyTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string HoldTheAudit = "BEGIN; LOCK TABLE ONLY yaf_audit IN ACCESS SHARE MODE";
    private static readonly DateOnly s_january = new(2026, 1, 1);
    private static readonly DateTimeOffset s_inFebruary = new(2026, 2, 10, 0, 0, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task DropMonth_ReaderHoldsTheParent_BothFinish()
    {
        var database = await NewDatabaseAsync();
        var reader = new NpgsqlConnection(database.RuntimeConnectionString);
        await using (reader.ConfigureAwait(true))
        {
            await reader.OpenAsync(_ct).ConfigureAwait(true);
            await RunAsync(reader, HoldTheAudit);
            var drop = DropExpiredAsync(database);
            await UntilWaitingAsync(database, 1, drop);

            await RunAsync(reader, "SELECT count(*)::text FROM yaf_audit WHERE occurred_at < '2026-02-01Z'");
            await RunAsync(reader, "COMMIT");
            await drop.ConfigureAwait(true);
        }

        (await MigratorAsync(database, "SELECT coalesce(to_regclass('yaf_audit_y2026m01')::text, '-')")).Should().Be("-");
    }

    [Fact]
    public async Task DropMonth_ReaderOfTheSeals_BothFinish()
    {
        var database = await NewDatabaseAsync();
        var reader = new NpgsqlConnection(database.RuntimeConnectionString);
        await using (reader.ConfigureAwait(true))
        {
            await reader.OpenAsync(_ct).ConfigureAwait(true);
            await RunAsync(reader, "BEGIN; LOCK TABLE ONLY yaf_audit_seals IN ACCESS SHARE MODE");
            var drop = DropExpiredAsync(database);
            await UntilWaitingAsync(database, 1, drop);

            await RunAsync(reader, "SELECT count(*)::text FROM yaf_audit_seals WHERE occurred_at < '2026-02-01Z'");
            await RunAsync(reader, "COMMIT");
            await drop.ConfigureAwait(true);
        }

        (await MigratorAsync(database, "SELECT coalesce(to_regclass('yaf_audit_seals_y2026m01')::text, '-')")).Should().Be("-");
    }

    [Fact]
    public Task DropMonth_VerifierRunning_BothFinish() => DropWhileVerifyingAsync(inTransaction: false);

    // The verifier inside a transaction of its caller, as a query handler under EfQueryTransaction runs it: a lock it takes is held to the end.
    [Fact]
    public Task DropMonth_VerifierInCallersTransaction_BothFinish() => DropWhileVerifyingAsync(inTransaction: true);

    // The drop waits behind a reader of yaf_audit; the verifier starts and waits too; the reader commits. The verifier must not hold
    // yaf_audit_seals while it asks for yaf_audit, which the drop then holds.
    private async Task DropWhileVerifyingAsync(bool inTransaction)
    {
        var database = await NewDatabaseAsync().ConfigureAwait(true);
        var reader = new NpgsqlConnection(database.RuntimeConnectionString);
        await using (reader.ConfigureAwait(true))
        {
            await reader.OpenAsync(_ct).ConfigureAwait(true);
            await RunAsync(reader, HoldTheAudit).ConfigureAwait(true);
            var drop = DropExpiredAsync(database);
            await UntilWaitingAsync(database, 1, drop).ConfigureAwait(true);
            var verify = VerifyAsync(database, inTransaction);
            await UntilWaitingAsync(database, 2, drop, verify).ConfigureAwait(true);

            await RunAsync(reader, "COMMIT").ConfigureAwait(true);
            await drop.ConfigureAwait(true);
            var (intact, deadlocks) = await verify.ConfigureAwait(true);

            intact.Should().BeTrue();
            deadlocks.Should().BeEmpty();
        }
    }

    // A database migrated by the migrator of AddYafPostgres, with a course saved in January and one in February.
    private async Task<YafTestDatabase> NewDatabaseAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"drops_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        using var january = NewInstance(database, s_january.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        using (var scope = january.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
        }

        using var february = NewInstance(database, s_inFebruary);
        await SaveCourseAsync(january, "One").ConfigureAwait(true);
        await SaveCourseAsync(february, "Two").ConfigureAwait(true);
        return database;
    }

    private Instance<CourseContext> NewInstance(YafTestDatabase database, DateTimeOffset at, Action<IServiceCollection>? configure = null) => new(
        database.RuntimeConnectionString,
        _tenant,
        [
            .. _keys,
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-maintenance", database.MaintenanceConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Maintenance", database.MaintenanceRole),
        ],
        new TestClock(at).TimeProvider,
        configure);

    // The drop of January by the partition maintenance, on a background host, as its scheduler runs it.
    private Task DropExpiredAsync(YafTestDatabase database) => Task.Run(
        async () =>
        {
            using var maintenance = NewInstance(database, s_inFebruary, services =>
            {
                var scope = services.Single(d => d.ServiceType.FullName == "YAF.Application.Context.ExecutionContextScope").ServiceType;
                services.RemoveAll<IExecutionContextAccessor>();
                services.AddScoped(typeof(IExecutionContextAccessor), provider => provider.GetRequiredService(scope));
            });
            using var scope = maintenance.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IPartitionMaintenance>().DropExpiredAsync(s_january, _ct).ConfigureAwait(true);
        },
        _ct);

    // The verifier as the system principal in a cross-tenant elevation, optionally in a transaction of the caller that has read nothing; its
    // outcome and the log records of its host that name a deadlock, such as a failed command or a retry of the execution strategy.
    private Task<(bool Intact, List<FakeLogRecord> Deadlocks)> VerifyAsync(YafTestDatabase database, bool inTransaction) => Task.Run(
        async () =>
        {
            using var system = NewInstance(database, s_inFebruary, services =>
            {
                services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-verification", _tenant));
                services.AddLogging(logging => logging.AddFakeLogging());
            });
            using var scope = system.CreateScope();
            var services = scope.ServiceProvider;
            var verifier = services.GetRequiredService<IAuditChainVerifier>();
            var elevation = await services.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-verification", _ct).ConfigureAwait(true);
            bool intact;
            await using (elevation.ConfigureAwait(true))
            {
                var context = services.GetRequiredService<CourseContext>();
                intact = !inTransaction
                    ? await verifier.VerifyAsync(_ct).ConfigureAwait(true)
                    : await context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        var transaction = await context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
                        await using var disposeTransaction = transaction.ConfigureAwait(true);
                        var result = await verifier.VerifyAsync(_ct).ConfigureAwait(true);
                        await transaction.CommitAsync(_ct).ConfigureAwait(true);
                        return result;
                    }).ConfigureAwait(true);
            }

            var deadlocks = services.GetRequiredService<FakeLogCollector>().GetSnapshot()
                .Where(record => record.Exception?.ToString().Contains(PostgresErrorCodes.DeadlockDetected, StringComparison.Ordinal) == true)
                .ToList();
            return (intact, deadlocks);
        },
        _ct);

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

    // Waits until the database has the given number of lock requests not granted; a task that ends first ends the wait with its outcome.
    private async Task UntilWaitingAsync(YafTestDatabase database, int waiting, params Task[] running)
    {
        const string Waiting =
            "SELECT count(*)::text FROM pg_locks WHERE NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())";
        while (int.Parse(await AdministratorAsync(database, Waiting).ConfigureAwait(true), CultureInfo.InvariantCulture) < waiting)
        {
            if (running.FirstOrDefault(task => task.IsCompleted) is { } done)
            {
                await done.ConfigureAwait(true);
                throw new InvalidOperationException($"A task ended before {waiting} lock requests waited.");
            }

            await Task.Delay(20, _ct).ConfigureAwait(true);
        }
    }

    // As the migrator login, which owns the tables, with row-level security bypassed; the first value.
    private Task<string> MigratorAsync(YafTestDatabase database, string statement) => OnceAsync(
        database.MigratorConnectionString, $"BEGIN; SELECT set_config('yaf.bypass_rls', 'on', true); {statement}");

    // As the container's superuser, in the test database, which sees every session's locks; the first value.
    private Task<string> AdministratorAsync(YafTestDatabase database, string statement) => OnceAsync(
        new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Database,
        }.ConnectionString,
        statement);

    private async Task<string> OnceAsync(string connectionString, string statements)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            return await RunAsync(connection, statements).ConfigureAwait(true);
        }
    }

    // Runs the statements, separated by semicolons, as one batch; the first value of the last one.
    private async Task<string> RunAsync(NpgsqlConnection connection, string statements)
    {
        var batch = new NpgsqlBatch(connection);
        await using (batch.ConfigureAwait(true))
        {
            foreach (var statement in statements.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                batch.BatchCommands.Add(new NpgsqlBatchCommand(statement));
            }

            var reader = await batch.ExecuteReaderAsync(_ct).ConfigureAwait(true);
            await using (reader.ConfigureAwait(true))
            {
                var value = string.Empty;
                do
                {
                    while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                    {
                        value = await reader.IsDBNullAsync(0, _ct).ConfigureAwait(true) ? string.Empty : reader.GetValue(0).ToString() ?? string.Empty;
                    }
                }
                while (await reader.NextResultAsync(_ct).ConfigureAwait(true));

                return value;
            }
        }
    }
}
