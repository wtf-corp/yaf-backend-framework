using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Registrations.Application;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// The Registrations migrator consumes nothing (05 §9; 06 §6): it runs the registrations of Registrations.Migrator's Program, which include
// AddYafMessaging, without a Messaging: key, and exits with 0. It migrates the database of the collection's host again, which finds nothing
// to apply and grants and checks as on the first run. It runs in Development, as the collection's host does.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class MigratorHostTests(RegistrationsApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrator_StartsWithoutMessagingSettingsAsync()
    {
        var settings = app.Services.GetRequiredService<IConfiguration>();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            ((string[])["ConnectionStrings", "Postgres", "Encryption"]).SelectMany(section => settings.GetSection(section).AsEnumerable()));

        // The three calls of Registrations.Migrator's Program.
        builder.AddRegistrationsApplication();
        builder.AddRegistrationsInfrastructure();
        builder.Services.AddHostedService<MigratorWorker<RegistrationsDbContext>>();
        using var host = builder.Build();

        await host.RunAsync(_ct).WaitAsync(TimeSpan.FromMinutes(1), _ct).ConfigureAwait(true);

        builder.Configuration.GetSection("Messaging").Exists().Should().BeFalse();
        Environment.ExitCode.Should().Be(0);
    }
}
