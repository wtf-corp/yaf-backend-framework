using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// Each test starts a factory of its own over tests/Fixtures/IntegrationTestApp, whose types are internal to that app (CA1515), so a
// public class fixture could not name them.
public sealed class WebApplicationFactoryTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Start_AppliesMigrations()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<TestAppContext>().Database;

        var applied = await database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        applied.Should().NotBeEmpty().And.Equal(database.GetMigrations());
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Clock_ReplacesTheTimeProvider()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var timeProvider = factory.Services.GetRequiredService<TimeProvider>();

        timeProvider.Should().BeSameAs(factory.Clock.TimeProvider);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task ContentRoot_IsTheTestApps()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var contentRoot = factory.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;

        Path.TrimEndingDirectorySeparator(contentRoot).Should().Be(Path.GetDirectoryName(typeof(TestAppContext).Assembly.Location));
    }

    [Fact]
    public void NewTenant_GivesADistinctTenant()
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");

        var first = factory.NewTenant();

        first.Should().NotBe(factory.NewTenant());
    }

    [Fact]
    public void Production_Throws()
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        using var production = factory.WithWebHostBuilder(builder => builder.UseEnvironment(Environments.Production));

        var start = () => production.Services;

        start.Should().Throw<InvalidOperationException>().WithMessage("*Production*");
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }
}
