using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using NpgsqlTypes;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// 05 §4; plan 0032 "What isolates yaf_jobs", deviation 2 (T39): the migration CourseJobs puts yaf_jobs under the policy yaf_tenant.
// RowLevelSecurityAssert skips a table marked shared across tenants, so these tests check the policy with SQL of their own, as the runtime
// login, outside any context so that no interceptor sends a setting. A job without a tenant is seen and written only inside an elevation.
[Trait("Category", "Docker")]
[Control("S4")]
public sealed class JobsSchemaTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Insert =
        "INSERT INTO yaf_jobs (id, tenant_id, name, queue, payload, correlation_id, not_before, attempts, max_attempts, claim_no, "
        + "created_at, status, dedup_key) VALUES (gen_random_uuid(), $1, 'test.job', 'default', '{}', gen_random_uuid(), now(), 0, 5, 0, "
        + "now(), 'pending', $2) RETURNING id::text";

    private const string Select = "SELECT id::text FROM yaf_jobs";

    // Whether row-level security is enabled and forced on yaf_jobs, and its policies with the commands they cover.
    private const string PolicyState =
        """
        SELECT concat_ws(' ', c.relrowsecurity::text, c.relforcerowsecurity::text, p.polname::text, p.polcmd::text)
        FROM pg_class c LEFT JOIN pg_policy p ON p.polrelid = c.oid WHERE c.relname = 'yaf_jobs'
        """;

    private const string Settings = "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', $2, true)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task JobOfAnotherTenant_IsInvisible()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct);
        var (owner, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var id = await RunAsync(database.MigratorConnectionString, tenant: null, bypass: true, InsertJob, owner, null);

        (await RunAsync(database.RuntimeConnectionString, other, bypass: false, SelectJobs)).Should().BeEmpty();
        (await RunAsync(database.RuntimeConnectionString, owner, bypass: false, SelectJobs)).Should().Equal(id);
    }

    [Fact]
    public async Task Table_IsEnabledForcedAndHasThePolicy()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct);

        var state = await RunAsync(
            database.MigratorConnectionString,
            tenant: null,
            bypass: false,
            connection => new(PolicyState, connection));

        state.Should().Equal("true true yaf_tenant *");
    }

    [Fact]
    public async Task JobWithoutATenant_IsVisibleOnlyInsideAnElevation()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct);
        var id = await RunAsync(database.MigratorConnectionString, tenant: null, bypass: true, InsertJob, null, null);

        (await RunAsync(database.RuntimeConnectionString, Guid.CreateVersion7(), bypass: false, SelectJobs))
            .Should().BeEmpty();
        (await RunAsync(database.RuntimeConnectionString, tenant: null, bypass: false, SelectJobs)).Should().BeEmpty();
        (await RunAsync(database.RuntimeConnectionString, tenant: null, bypass: true, SelectJobs)).Should().Equal(id);
    }

    [Fact]
    public async Task JobWithoutATenant_CannotBeWrittenWithoutOne()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct);

        var insert = () => RunAsync(database.RuntimeConnectionString, Guid.CreateVersion7(), bypass: false, InsertJob, null, null);

        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task TwoOpenKeyedJobsWithoutATenant_Conflict()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct);
        await RunAsync(database.RuntimeConnectionString, tenant: null, bypass: true, InsertJob, null, "key-1");

        var second = () => RunAsync(database.RuntimeConnectionString, tenant: null, bypass: true, InsertJob, null, "key-1");

        (await second.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public void GeneratedMigration_DeclaresTheIndexWithNullsNotDistinct()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);
        var migrations = context.GetService<IMigrationsAssembly>().Migrations.Keys.Order(StringComparer.Ordinal).ToList();
        var jobs = migrations.Single(id => id.EndsWith("_CourseJobs", StringComparison.Ordinal));

        var script = context.GetService<IMigrator>().GenerateScript(migrations[migrations.IndexOf(jobs) - 1], jobs);

        script.Should().Contain("CREATE UNIQUE INDEX ix_yaf_jobs_dedup ON yaf_jobs (tenant_id, name, dedup_key) NULLS NOT DISTINCT")
            .And.Contain("CREATE TABLE yaf_cron_occurrences")
            .And.Contain("CREATE POLICY yaf_tenant ON \"yaf_jobs\"");
    }

    private static NpgsqlCommand InsertJob(NpgsqlConnection connection) => new(Insert, connection);

    private static NpgsqlCommand SelectJobs(NpgsqlConnection connection) => new(Select, connection);

    // Runs the command it creates in one transaction with the tenant settings, past EF Core; the values are its parameters $1 (uuid) and
    // $2 (text), a null as a null of that type. Returns the first column of its rows.
    private async Task<List<string>> RunAsync(
        string connectionString, Guid? tenant, bool bypass, Func<NpgsqlConnection, NpgsqlCommand> create, params object?[] values)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var settings = new NpgsqlCommand(Settings, connection, transaction)
                {
                    Parameters = { new() { Value = tenant?.ToString() ?? string.Empty }, new() { Value = bypass ? "on" : "off" } },
                };
                await using (settings.ConfigureAwait(true))
                {
                    await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                var rows = new List<string>();
                var command = create(connection);
                await using (command.ConfigureAwait(true))
                {
                    for (var i = 0; i < values.Length; i++)
                    {
                        var type = i == 0 ? NpgsqlDbType.Uuid : NpgsqlDbType.Text;
                        command.Parameters.Add(new() { Value = values[i] ?? DBNull.Value, NpgsqlDbType = type });
                    }

                    var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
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
}
