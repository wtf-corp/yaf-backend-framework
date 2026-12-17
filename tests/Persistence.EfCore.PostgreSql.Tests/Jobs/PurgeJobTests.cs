using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// The cron job yaf.jobs.purge end to end on PostgreSQL (07 §1.1, Jobs:Retention; §3; plan 0034, T21): a started host with UseJobs triggers the
// occurrence of 03:15, its runner of queue cron claims and runs it, and the purge removes the succeeded and failed jobs completed before now
// minus the default retention of 3 days, and the occurrences recorded before then except the latest of each cron job. The test writes and reads
// the rows as the migrator, with row-level security bypassed. The host's clock moves on by a poll interval while the test waits, so the runner
// claims the occurrence also when the trigger's signal came before the runner waited for one.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class PurgeJobTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Purge = "yaf.jobs.purge";
    private const string Other = "tests.other";

    private static readonly DateTimeOffset s_now = new(2026, 12, 16, 3, 15, 5, TimeSpan.Zero);
    private static readonly DateTimeOffset s_today = new(2026, 12, 16, 3, 15, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new(s_now);

    // The purge last ran four days ago, so the first tick triggers today's occurrence and records the three between as skipped, at now.
    [Fact]
    public async Task CronJobPurge_RemovesOldFinishedRowsAndOccurrences()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"purge_{Guid.CreateVersion7():N}", _ct);
        await JobAsync(database, "succeeded", s_now.AddDays(-4));
        await JobAsync(database, "failed", s_now.AddDays(-4));
        Guid[] kept =
        [
            await JobAsync(database, "succeeded", s_now.AddDays(-2)),
            await JobAsync(database, "parked", s_now.AddDays(-4)),
            await JobAsync(database, "pending", null),
        ];
        await OccurrenceAsync(database, Purge, s_today.AddDays(-4));
        await OccurrenceAsync(database, Other, s_today.AddDays(-10));
        await OccurrenceAsync(database, Other, s_today.AddDays(-5));
        using var host = JobsHost(database);
        await host.StartAsync(_ct);

        await Eventually.Async(
            async () =>
            {
                _clock.Advance(TimeSpan.FromSeconds(2));
                var status = await QueryAsync(database, connection => new("SELECT status FROM yaf_jobs WHERE name = 'yaf.jobs.purge'", connection), row => row.GetString(0))
                    .ConfigureAwait(true);
                status.Should().Equal("succeeded");
            },
            TimeSpan.FromSeconds(30),
            _ct);
        await host.StopAsync(_ct);

        var jobs = await QueryAsync(database, connection => new("SELECT id FROM yaf_jobs WHERE name <> 'yaf.jobs.purge'", connection), row => row.GetGuid(0));
        var occurrences = await QueryAsync(
            database,
            connection => new("SELECT job_name, scheduled_for FROM yaf_cron_occurrences", connection),
            row => (row.GetString(0), row.GetFieldValue<DateTimeOffset>(1)));

        jobs.Should().BeEquivalentTo(kept);
        occurrences.Should().BeEquivalentTo(
            [(Purge, s_today.AddDays(-3)), (Purge, s_today.AddDays(-2)), (Purge, s_today.AddDays(-1)), (Purge, s_today), (Other, s_today.AddDays(-5))]);
    }

    // A host of the test model with AddYafJobs and UseJobs on the test's database, on the test's clock.
    private IHost JobsHost(YafTestDatabase database)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString)]);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        return builder.Build();
    }

    // A job of a tenant on queue default, created and completed at the instant; a pending one is not completed and is due only tomorrow.
    private async Task<Guid> JobAsync(YafTestDatabase database, string status, DateTimeOffset? completedAt)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(database, connection => new(
            "INSERT INTO yaf_jobs (id, tenant_id, name, queue, payload, correlation_id, not_before, attempts, max_attempts, claim_no, created_at, "
            + "completed_at, status) VALUES ($1, $2, 'tests.course-reminder', 'default', '{}', $3, $4, 0, 3, 0, $5, $6, $7)", connection)
        {
            Parameters =
            {
                new() { Value = id }, new() { Value = Guid.CreateVersion7() }, new() { Value = Guid.CreateVersion7() },
                new() { Value = completedAt ?? s_now.AddDays(1) }, new() { Value = completedAt ?? s_now.AddDays(-4) },
                new() { Value = completedAt is { } at ? at : DBNull.Value }, new() { Value = status },
            },
        }).ConfigureAwait(true);
        return id;
    }

    // A triggered occurrence without a job row, recorded at the instant it was scheduled for.
    private Task OccurrenceAsync(YafTestDatabase database, string job, DateTimeOffset scheduledFor) => ExecuteAsync(database, connection => new(
        "INSERT INTO yaf_cron_occurrences (job_name, scheduled_for, status, created_at) VALUES ($1, $2, 'triggered', $2)", connection)
    {
        Parameters = { new() { Value = job }, new() { Value = scheduledFor } },
    });

    private async Task ExecuteAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
        => await QueryAsync(database, create, _ => 0).ConfigureAwait(true);

    // Runs the command it creates as the migrator login, which owns the tables, with row-level security bypassed, and reads each row.
    private async Task<List<T>> QueryAsync<T>(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create, Func<NpgsqlDataReader, T> read)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var bypass = new NpgsqlCommand("SELECT set_config('yaf.tenant_ids', '', false), set_config('yaf.bypass_rls', 'on', false)", connection);
            var command = create(connection);
            await using (bypass.ConfigureAwait(true))
            await using (command.ConfigureAwait(true))
            {
                await bypass.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                await using (reader.ConfigureAwait(true))
                {
                    var rows = new List<T>();
                    while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                    {
                        rows.Add(read(reader));
                    }

                    return rows;
                }
            }
        }
    }
}
