using IntegrationTestApp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Testing.Integration.Tests.Security;

// The cross-tenant request suite leaves out yaf_leases, a table of no tenant's data (owner's decision of 2026-12-17 on #1754; plan 0034, T3),
// and only that table. Each request the suite sends first runs the test's statement against the app's database, so the rows change between
// the suite's read before and its read after, in the order #1840 forced on a singleton worker's lease: the first request inserts the lease,
// each later one renews it.
public sealed class CrossTenantLeaseTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public Task LeaseWrittenBetweenTheTwoReads_IsNoChange() => RunAsync(connection => new NpgsqlCommand(
        "INSERT INTO yaf_leases (name, holder, expires_at, renewed_at) VALUES ('probe', 'host-1', TIMESTAMPTZ '2026-01-01 00:00:30Z', TIMESTAMPTZ '2026-01-01 00:00:00Z') "
        + "ON CONFLICT (name) DO UPDATE SET expires_at = yaf_leases.expires_at + INTERVAL '1 second', renewed_at = yaf_leases.renewed_at + INTERVAL '1 second'",
        connection));

    [Fact]
    [Trait("Category", "Docker")]
    public async Task CronOccurrenceWrittenBetweenTheTwoReads_FailsTheSuite()
    {
        var run = () => RunAsync(connection => new NpgsqlCommand(
            "INSERT INTO yaf_cron_occurrences (job_name, scheduled_for, created_at, status) VALUES ('probe', TIMESTAMPTZ '2026-01-01 00:00:00Z', TIMESTAMPTZ '2026-01-01 00:00:00Z', 'Pending') "
            + "ON CONFLICT DO NOTHING",
            connection));

        await run.Should().ThrowAsync<YafAssertionException>().WithMessage("*A row of the app's tables changed.*");
    }

    private static async Task RunAsync(Func<NpgsqlConnection, NpgsqlCommand> statement)
    {
        using var factory = new WritingFactory(statement);
        await factory.InitializeAsync().ConfigureAwait(true);
        await new Suite(factory).ForeignTenantIsRefused().ConfigureAwait(true);
    }

    // Runs the statement at each request, before the app's own pipeline.
    private sealed class WritingFactory(Func<NpgsqlConnection, NpgsqlCommand> statement) : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter>(new Writer(statement)));
        }

        private sealed class Writer(Func<NpgsqlConnection, NpgsqlCommand> statement) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                var connectionString = app.ApplicationServices.GetRequiredService<IConfiguration>().GetConnectionString("app");
                app.Use(async (context, call) =>
                {
                    var connection = new NpgsqlConnection(connectionString);
                    await using (connection.ConfigureAwait(false))
                    {
                        await connection.OpenAsync(context.RequestAborted).ConfigureAwait(false);
                        var command = statement(connection);
                        await using (command.ConfigureAwait(false))
                        {
                            await command.ExecuteNonQueryAsync(context.RequestAborted).ConfigureAwait(false);
                        }
                    }

                    await call(context).ConfigureAwait(false);
                });
                next(app);
            };
        }
    }

    private sealed class Suite(YafWebApplicationFactory<Program, TestAppContext> factory) : CrossTenantRequests<Program, TestAppContext>(factory);
}
