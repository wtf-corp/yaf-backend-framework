using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// Each test starts a factory of its own over tests/Fixtures/IntegrationTestApp, whose types are internal to that app (CA1515), so a
// public class fixture could not name them.
public sealed class WebApplicationFactoryTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Start_RunsTheServicesMigrator()
    {
        using var factory = new CountingFactory();
        await factory.InitializeAsync().ConfigureAwait(true);
        using var scope = factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<TestAppContext>().Database;

        var applied = await database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        factory.Migrations.Should().Be(1);
        applied.Should().NotBeEmpty().And.Equal(database.GetMigrations());
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task App_ConnectsAsTheRuntimeRole()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var scope = factory.Services.CreateScope();
        var connection = scope.ServiceProvider.GetRequiredService<TestAppContext>().Database.GetDbConnection();
        await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT current_user";

        var user = await command.ExecuteScalarAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);

        user.Should().Be("app_runtime");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task SeedAsync_RunsUnderTheGivenTenantAndActor()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var tenant = factory.NewTenant();
        var actor = Principal.User(UserId.New());
        IExecutionContext? context = null;

        await factory.SeedAsync(tenant, actor, async services =>
        {
            context = services.GetRequiredService<IExecutionContextAccessor>().Current;
            var db = services.GetRequiredService<TestAppContext>();
            db.Add(new NoteData { Id = Guid.CreateVersion7() });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        }).ConfigureAwait(true);
        List<Guid> tenants = [];
        await factory.SeedAsync(tenant, actor, async services => tenants = await services.GetRequiredService<TestAppContext>()
            .Set<NoteData>().Select(note => note.TenantId).ToListAsync(TestContext.Current.CancellationToken).ConfigureAwait(true))
            .ConfigureAwait(true);

        context.Should().NotBeNull();
        context!.TenantId.Should().Be(tenant);
        context.Actor.Should().Be(actor);
        context.Origin.Should().Be("test");
        tenants.Should().Equal(tenant.Value);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task SecurityEvents_ListsWhatTheAppRecorded()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        var tenant = factory.NewTenant();

        await factory.SeedAsync(tenant, Principal.User(UserId.New()), services =>
        {
            services.GetRequiredService<ISecurityEventRecorder>().Record(new SecurityEvent
            {
                Type = SecurityEventTypes.AuthzDenied,
                Severity = SecurityEventSeverity.Warning,
                Outcome = SecurityEventOutcome.Denied,
                Reason = "test.denied",
            });
            return Task.CompletedTask;
        }).ConfigureAwait(true);

        var recorded = factory.SecurityEvents.Should().ContainSingle(e => e.Tenant == tenant).Which;
        recorded.Type.Should().Be(SecurityEventTypes.AuthzDenied);
        recorded.Reason.Should().Be("test.denied");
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

    // Counts the runs of the app's own migrator, which it wraps.
    private sealed class CountingFactory() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        private int _migrations;

        public int Migrations => Volatile.Read(ref _migrations);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var app = services.Last(service => service.ServiceType == typeof(IDatabaseMigrator<TestAppContext>));
                services.AddSingleton<IDatabaseMigrator<TestAppContext>>(
                    provider => new CountingMigrator(this, (IDatabaseMigrator<TestAppContext>)app.ImplementationFactory!(provider)));
            });
        }

        private sealed class CountingMigrator(CountingFactory factory, IDatabaseMigrator<TestAppContext> migrator)
            : IDatabaseMigrator<TestAppContext>
        {
            public Task MigrateAsync(CancellationToken ct)
            {
                Interlocked.Increment(ref factory._migrations);
                return migrator.MigrateAsync(ct);
            }
        }
    }
}
