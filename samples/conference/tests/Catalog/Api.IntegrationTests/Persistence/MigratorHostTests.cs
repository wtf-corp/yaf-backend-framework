using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The catalog's migrator neither publishes nor consumes (05 §9; 06 §6): it runs the registrations of Catalog.Migrator's Program, which
// include AddYafMessaging, without a Messaging: key, and exits with 0. It migrates the database of the collection's host again, which
// finds nothing to apply and grants and checks as on the first run. It runs in Development, as the collection's host does.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class MigratorHostTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrator_StartsWithoutMessagingSettingsAsync()
    {
        var settings = app.Services.GetRequiredService<IConfiguration>();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            ((string[])["ConnectionStrings", "Postgres", "Encryption", "QuietHours"]).SelectMany(section => settings.GetSection(section).AsEnumerable()));

        // The three calls of Catalog.Migrator's Program.
        builder.AddCatalogApplication();
        builder.AddCatalogInfrastructure();
        builder.Services.AddHostedService<MigratorWorker<CatalogDbContext>>();
        using var host = builder.Build();

        await host.RunAsync(_ct).WaitAsync(TimeSpan.FromMinutes(1), _ct).ConfigureAwait(true);

        builder.Configuration.GetSection("Messaging").Exists().Should().BeFalse();
        Environment.ExitCode.Should().Be(0);
    }
}
