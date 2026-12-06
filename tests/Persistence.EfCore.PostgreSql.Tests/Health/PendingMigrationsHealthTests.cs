using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Infrastructure.Health;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Health;

// 05 §9, 12 §6; plan 0020, T57. The pending-migrations check carries startup and ready: it reads the migration history as the runtime
// role, which may only SELECT it, and fails while a migration of the context is not in it.
[Trait("Category", "Docker")]
public sealed class PendingMigrationsHealthTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string CheckName = "yaf.migrations.CourseContext";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task MigrationsPending_StartupAndReadinessUnhealthy()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"pending_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, c => new(
            "DELETE FROM __ef_migrations_history WHERE migration_id = (SELECT max(migration_id) FROM __ef_migrations_history)", c));
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var startup = await CheckAsync(services, YafHealthTags.Startup);
        var ready = await CheckAsync(services, YafHealthTags.Ready);

        startup.Status.Should().Be(HealthStatus.Unhealthy);
        ready.Status.Should().Be(HealthStatus.Unhealthy);
        var entry = startup.Entries.Should().ContainKey(CheckName).WhoseValue;
        entry.Status.Should().Be(HealthStatus.Unhealthy);
        entry.Description.Should().BeNull();
        entry.Exception.Should().BeNull();
        entry.Data.Should().BeEmpty();
        ready.Entries[CheckName].Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task MigrationsApplied_StartupHealthy()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"applied_{Guid.CreateVersion7():N}", _ct);
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var startup = await CheckAsync(services, YafHealthTags.Startup);
        var ready = await CheckAsync(services, YafHealthTags.Ready);

        startup.Status.Should().Be(HealthStatus.Healthy);
        startup.Entries.Should().ContainSingle().Which.Value.Tags.Should().BeEquivalentTo([YafHealthTags.Startup, YafHealthTags.Ready]);
        ready.Status.Should().Be(HealthStatus.Healthy);
    }

    // The migrator leaves the runtime role SELECT on the history (plan 0019, T7); without it the check cannot read the history and fails.
    [Fact]
    public async Task Check_ReadsTheHistoryAsTheRuntimeRole()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"history_role_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(
            database,
            c => new("SELECT set_config('yaf_test.role', $1, false)", c) { Parameters = { new() { Value = database.RuntimeRole } } },
            c => new("DO $$ BEGIN EXECUTE format('REVOKE SELECT ON __ef_migrations_history FROM %I', current_setting('yaf_test.role')); END $$", c));
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var startup = await CheckAsync(services, YafHealthTags.Startup);

        startup.Status.Should().Be(HealthStatus.Unhealthy);
        var entry = startup.Entries.Should().ContainKey(CheckName).WhoseValue;
        entry.Description.Should().BeNull();
        entry.Exception.Should().BeNull();
    }

    // As the migrator's role, which owns the history table, one connection for all commands: REVOKE takes no parameter, so the role's name
    // goes through a session setting.
    private async Task AsMigratorAsync(YafTestDatabase database, params Func<NpgsqlConnection, NpgsqlCommand>[] commands)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            foreach (var create in commands)
            {
                var command = create(connection);
                await using (command.ConfigureAwait(true))
                {
                    await command.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }
            }
        }
    }

    private Task<HealthReport> CheckAsync(IServiceProvider services, string tag) =>
        services.GetRequiredService<HealthCheckService>().CheckHealthAsync(registration => registration.Tags.Contains(tag), _ct);
}
