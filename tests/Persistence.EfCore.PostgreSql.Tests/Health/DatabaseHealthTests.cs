using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Infrastructure.Health;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Health;

// 12 §6 (ready), §9 item 4; plan 0020, T30. Readiness runs SELECT 1 through the context's connection, as the runtime role; liveness
// ignores the database, so a down database takes the instance out of rotation without restarting it.
[Trait("Category", "Docker")]
public sealed class DatabaseHealthTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string DatabaseCheck = "yaf.database.CourseContext";
    private const string MigrationsCheck = "yaf.migrations.CourseContext";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task DatabaseDown_ReadinessUnhealthyAndLivenessHealthy()
    {
        var port = ClosedPort();
        var password = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var connectionString = $"Host=127.0.0.1;Port={port};Database=courses;Username=courses_runtime;Password={password}";
        await using var services = MigratedDatabase.Services(new YafTestDatabase(connectionString, connectionString, "courses_runtime"), null);

        var ready = await CheckAsync(services, YafHealthTags.Ready);
        var live = await CheckAsync(services, YafHealthTags.Live);

        ready.Status.Should().Be(HealthStatus.Unhealthy);
        ready.Entries.Should().ContainKeys(DatabaseCheck, MigrationsCheck);
        new[] { ready.Entries[DatabaseCheck], ready.Entries[MigrationsCheck] }.Should().AllSatisfy(entry =>
        {
            entry.Status.Should().Be(HealthStatus.Unhealthy);
            entry.Description.Should().BeNull();
            entry.Exception.Should().BeNull();
            entry.Data.Should().BeEmpty();
        });
        live.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task DatabaseUp_ReadinessHealthy()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"health_up_{Guid.CreateVersion7():N}", _ct);
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var ready = await CheckAsync(services, YafHealthTags.Ready);

        ready.Status.Should().Be(HealthStatus.Healthy);
        ready.Entries[DatabaseCheck].Tags.Should().Equal(YafHealthTags.Ready);
    }

    [Fact]
    public async Task Check_RunsAsTheRuntimeRole()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"health_role_{Guid.CreateVersion7():N}");
        await DenyLoginAsync(database.RuntimeRole);

        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var ready = await CheckAsync(services, YafHealthTags.Ready);

        ready.Status.Should().Be(HealthStatus.Unhealthy);
        var entry = ready.Entries[DatabaseCheck];
        entry.Status.Should().Be(HealthStatus.Unhealthy);
        entry.Description.Should().BeNull();
        entry.Exception.Should().BeNull();
    }

    // As the container's superuser: ALTER ROLE takes no parameter, so the role's name goes through a session setting.
    private async Task DenyLoginAsync(string role)
    {
        var connection = new NpgsqlConnection(postgres.ConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            await RunAsync(connection, c => new("SELECT set_config('yaf_test.role', $1, false)", c) { Parameters = { new() { Value = role } } })
                .ConfigureAwait(true);
            await RunAsync(connection, c => new("DO $$ BEGIN EXECUTE format('ALTER ROLE %I NOLOGIN', current_setting('yaf_test.role')); END $$", c))
                .ConfigureAwait(true);
        }
    }

    private async Task RunAsync(NpgsqlConnection connection, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var command = create(connection);
        await using (command.ConfigureAwait(true))
        {
            await command.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
        }
    }

    private Task<HealthReport> CheckAsync(IServiceProvider services, string tag) =>
        services.GetRequiredService<HealthCheckService>().CheckHealthAsync(registration => registration.Tags.Contains(tag), _ct);

    // A port nothing listens on: bound, then released.
    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
