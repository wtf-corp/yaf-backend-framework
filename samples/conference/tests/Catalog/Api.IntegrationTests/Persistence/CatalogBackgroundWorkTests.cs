using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using YAF.Application.Jobs;
using YAF.Application.Telemetry;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The catalog's background work (07 §1, §3; 05 §2, §4; plan 0033, T8): the API runs a job runner for each queue and the cron trigger, the
// migrator runs neither, and yaf_jobs is under the tenant policy. RowLevelSecurityAssert skips yaf_jobs, which is marked shared across
// tenants because a job may have no tenant, so the policy is checked with SQL of the test's own, as the runtime login, outside any context
// so that no interceptor sends a setting (plan 0032, deviation 2).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class CatalogBackgroundWorkTests(CatalogApiHost app)
{
    private const string Insert =
        "INSERT INTO yaf_jobs (id, tenant_id, name, queue, payload, correlation_id, not_before, attempts, max_attempts, claim_no, "
        + "created_at, status) VALUES (gen_random_uuid(), $1, 'catalog.test', 'default', '{}', gen_random_uuid(), now(), 0, 5, 0, now(), "
        + "'pending') RETURNING id::text";

    private const string Select = "SELECT id::text FROM yaf_jobs WHERE id = $1::uuid";

    private const string Settings = "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', 'off', true)";

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(10);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    // One transaction, rolled back, so that no runner ever sees the job: the policy reads the setting at each statement.
    [Fact]
    [Control("S4")]
    public async Task JobOfAnotherTenant_IsInvisibleWithoutElevationAsync()
    {
        var (owner, other) = (app.NewTenant(), app.NewTenant());
        var connection = new NpgsqlConnection(app.Services.GetRequiredService<IConfiguration>().GetConnectionString("catalog"));
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var id = (await RunAsync(transaction, owner.Value, InsertJob, owner.Value).ConfigureAwait(true)).Single();

                (await RunAsync(transaction, other.Value, SelectJob, id).ConfigureAwait(true)).Should().BeEmpty();
                (await RunAsync(transaction, owner.Value, SelectJob, id).ConfigureAwait(true)).Should().Equal(id);
                await transaction.RollbackAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    [Fact]
    public Task Host_RunsTheJobRunnersAndTheCronTriggerAsync() =>
        Eventually.Async(
            () =>
            {
                var records = app.Logs.GetSnapshot();
                records.Where(record => record.Id.Id == TelemetryCatalog.JobRunnerStarted)
                    .Select(record => record.GetStructuredStateValue("Queue"))
                    .Should().BeEquivalentTo("default", "cron", "maintenance");
                records.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.CronTriggerStarted);
                return Task.CompletedTask;
            },
            s_timeout,
            _ct);

    // The registrations of Catalog.Migrator's Program, as MigratorHostTests runs them: background work is registered, and nothing of it runs.
    [Fact]
    public async Task MigratorHost_RunsNoneAsync()
    {
        var settings = app.Services.GetRequiredService<IConfiguration>();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            ((string[])["ConnectionStrings", "Postgres", "Encryption", "QuietHours"]).SelectMany(section => settings.GetSection(section).AsEnumerable()));
        builder.AddCatalogApplication();
        builder.AddCatalogInfrastructure();
        builder.Services.AddHostedService<MigratorWorker<CatalogDbContext>>();
        builder.Services.AddFakeLogging();
        using var host = builder.Build();
        var hasJobs = host.Services.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IJobScheduler));
        var logs = host.Services.GetFakeLogCollector();

        // RunAsync disposes the host when its migrator has stopped it.
        await host.RunAsync(_ct).WaitAsync(TimeSpan.FromMinutes(1), _ct).ConfigureAwait(true);

        hasJobs.Should().BeTrue();
        logs.GetSnapshot().Should()
            .NotContain(record => record.Id.Id == TelemetryCatalog.JobRunnerStarted || record.Id.Id == TelemetryCatalog.CronTriggerStarted);
    }

    private static NpgsqlCommand InsertJob(NpgsqlTransaction transaction) => new(Insert, transaction.Connection, transaction);

    private static NpgsqlCommand SelectJob(NpgsqlTransaction transaction) => new(Select, transaction.Connection, transaction);

    // Runs the command it creates in the transaction, as the runtime login with the tenant setting and no elevation, past EF Core; the
    // value is its parameter $1. Returns the first column of its rows.
    private async Task<List<string>> RunAsync(
        NpgsqlTransaction transaction, Guid tenant, Func<NpgsqlTransaction, NpgsqlCommand> create, object value)
    {
        var settings = new NpgsqlCommand(Settings, transaction.Connection, transaction) { Parameters = { new() { Value = tenant.ToString() } } };
        await using (settings.ConfigureAwait(true))
        {
            await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
        }

        var rows = new List<string>();
        var command = create(transaction);
        await using (command.ConfigureAwait(true))
        {
            command.Parameters.Add(new() { Value = value });
            var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
            await using (reader.ConfigureAwait(true))
            {
                while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                {
                    rows.Add(reader.GetString(0));
                }
            }
        }

        return rows;
    }
}
