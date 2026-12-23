using IntegrationTestApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Http.RateLimiting;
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

    // The app keeps its outbox and inbox in its context (plan 0027, T41): its migration creates the three tables under the policy yaf_tenant,
    // and the host starts with the relay and the consumer of its in-memory transport.
    [Fact]
    [Trait("Category", "Docker")]
    public async Task App_WithMessaging_StartsAndItsTablesHaveThePolicy()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        List<string> tables = [];

        await factory.SeedAsync(factory.NewTenant(), Principal.User(UserId.New()), async services => tables = await services
            .GetRequiredService<TestAppContext>().Database.SqlQuery<string>(
                $"""
                SELECT c.relname::text AS "Value" FROM pg_class c JOIN pg_policy p ON p.polrelid = c.oid
                WHERE c.relrowsecurity AND c.relforcerowsecurity AND p.polname = 'yaf_tenant'
                """)
            .ToListAsync(TestContext.Current.CancellationToken).ConfigureAwait(true)).ConfigureAwait(true);

        tables.Should().BeEquivalentTo(["note_data", "yaf_outbox", "yaf_inbox", "yaf_inbox_dead", "yaf_jobs", "yaf_process_state"]);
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

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Host_HasACurrent256BitKeyForEveryPurpose()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var rings = await CurrentKeysAsync(factory).ConfigureAwait(true);

        rings.Keys.Should().Equal(KeyPurposes.All);
        rings.Values.Should().AllSatisfy(key => key.Should().HaveCount(32));
        rings.Values.Select(Convert.ToBase64String).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task TwoFactories_GetDifferentKeys()
    {
        using var first = await StartAsync().ConfigureAwait(true);
        using var second = await StartAsync().ConfigureAwait(true);

        var firstKeys = await CurrentKeysAsync(first).ConfigureAwait(true);
        var secondKeys = await CurrentKeysAsync(second).ConfigureAwait(true);

        foreach (var purpose in KeyPurposes.All)
        {
            firstKeys[purpose].Should().NotEqual(secondKeys[purpose], purpose);
        }
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task AppOverride_Wins()
    {
        var own = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using var factory = new AppKeyFactory(own);
        await factory.InitializeAsync().ConfigureAwait(true);

        var ring = await factory.Services.GetRequiredService<IKeyProvider>()
            .GetAsync(KeyPurposes.Encryption, TestContext.Current.CancellationToken).ConfigureAwait(true);

        ring.CurrentKeyId.Should().Be("app");
        Convert.ToBase64String(ring.Keys.Single(key => key.Id == "app").Material.Span).Should().Be(own);
    }

    // 15 §3.2: the shared hosts lift the limits, so that TokenAttacks and ApiKeyAttacks keep answering 401. The app calls only
    // AddAuthentication, which binds the limits for failed-credential throttling.
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Limits_AreLiftedByDefault()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        var limits = factory.Services.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;

        (limits.PerPrincipal.PermitsPerMinute, limits.PerAddress.PermitsPerMinute, limits.FailedCredentials.PermitsPerMinute)
            .Should().Be((1_000_000, 1_000_000, 1_000_000));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task ALimitSetByTheTest_Wins()
    {
        using var factory = await StartAsync().ConfigureAwait(true);
        using var limited = factory.WithWebHostBuilder(static builder => builder.ConfigureAppConfiguration(static configuration =>
            configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("RateLimiting:FailedCredentials:PermitsPerMinute", "5")])));

        var limits = limited.Services.GetRequiredService<IOptionsMonitor<RateLimitingOptions>>().CurrentValue;

        (limits.FailedCredentials.PermitsPerMinute, limits.PerAddress.PermitsPerMinute).Should().Be((5, 1_000_000));
    }

    private static async Task<Dictionary<string, byte[]>> CurrentKeysAsync(YafWebApplicationFactory<Program, TestAppContext> factory)
    {
        var provider = factory.Services.GetRequiredService<IKeyProvider>();
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var purpose in KeyPurposes.All)
        {
            var ring = await provider.GetAsync(purpose, TestContext.Current.CancellationToken).ConfigureAwait(true);
            keys[purpose] = ring.Keys.Should().ContainSingle(key => key.Id == ring.CurrentKeyId, purpose).Which.Material.ToArray();
        }

        return keys;
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }

    // Configures a key of its own for the purpose encryption before the factory's settings, as the app's own configuration files do.
    private sealed class AppKeyFactory(string key) : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            [
                KeyValuePair.Create<string, string?>($"Encryption:Keys:{KeyPurposes.Encryption}:app", key),
                KeyValuePair.Create<string, string?>($"Encryption:Current:{KeyPurposes.Encryption}", "app"),
            ]));
            base.ConfigureWebHost(builder);
        }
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
