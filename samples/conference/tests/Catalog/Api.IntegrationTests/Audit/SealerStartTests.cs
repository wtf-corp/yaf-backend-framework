using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Npgsql;
using YAF.Persistence.EfCore.Audit;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Audit;

// The test host runs the migrator before the app's hosted services start (05 §7; 15 §3.2; plan 0024, T18): the catalog's sealer seals at
// host start, so a sealer that started before the grants logged event 2007 once per host. Each test starts a catalog host of its own, so
// that its start is the one observed.
[Trait("Category", "Docker")]
public sealed class SealerStartTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task HostStart_SealerLogsNoFailureAsync()
    {
        using var app = new CatalogApiHost();
        await app.InitializeAsync().ConfigureAwait(true);

        app.Clock.Advance(new AuditOptions().SealInterval);

        // The last command of each sealer run counts the oldest unsealed row; once one ran, the run at start has ended.
        await Eventually.Async(
                () =>
                {
                    app.Logs.GetSnapshot().Should().Contain(
                        record => record.Category == "Microsoft.EntityFrameworkCore.Database.Command"
                            && record.Message.Contains("min(", StringComparison.OrdinalIgnoreCase)
                            && record.Message.Contains("yaf_audit_seals", StringComparison.Ordinal));
                    return Task.CompletedTask;
                },
                TimeSpan.FromSeconds(30),
                _ct)
            .ConfigureAwait(true);
        LogAssert.ContainsNo(app.Logs, "The audit sealer did not seal");
    }

    [Fact]
    public async Task MigratorFails_InitializeFailsAsync()
    {
        using var app = new MissingDatabaseHost();

        var initialize = async () => await app.InitializeAsync().ConfigureAwait(false);

        (await initialize.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).WithMessage("*'missing' is missing*");
    }

    // Points the migrator login at a database that does not exist; the login may not create one.
    private sealed class MissingDatabaseHost() : YafWebApplicationFactory<Program, CatalogDbContext>("catalog")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration(configuration =>
            {
                var migrator = new NpgsqlConnectionStringBuilder(configuration.Build().GetConnectionString("catalog-migrator"))
                {
                    Database = "missing",
                };
                configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:catalog-migrator", migrator.ConnectionString)]);
            });
        }
    }
}
