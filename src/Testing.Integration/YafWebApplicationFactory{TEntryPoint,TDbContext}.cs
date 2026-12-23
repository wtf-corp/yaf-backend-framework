using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Xunit;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;
using YAF.Testing.Integration.Telemetry;

namespace YAF.Testing.Integration;

/// <summary>
/// Starts the app of <typeparamref name="TEntryPoint"/> in memory over a PostgreSQL database of its own, migrated by the service's migrator
/// for <typeparamref name="TDbContext"/>, and a test clock in place of the app's <see cref="TimeProvider"/> (15 §3.2).
/// </summary>
/// <typeparam name="TEntryPoint">A type in the app's assembly, usually its <c>Program</c>; the app starts through that assembly's entry
/// point.</typeparam>
/// <typeparam name="TDbContext">The app's context, registered with <c>AddYafPostgres</c>; its migrations create the schema.</typeparam>
/// <remarks>
/// <see cref="InitializeAsync"/> starts a container through <see cref="YafPostgreSqlFixture"/> and creates a database with a migrator, a
/// runtime and a maintenance login (<see cref="YafPostgreSqlFixture.CreateDatabaseWithRolesAsync"/>). The app gets the runtime login as
/// <c>ConnectionStrings:&lt;connectionName&gt;</c>, the migrator login as <c>ConnectionStrings:&lt;connectionName&gt;-migrator</c>, the
/// maintenance login as <c>ConnectionStrings:&lt;connectionName&gt;-maintenance</c>, the runtime role as
/// <c>Postgres:Roles:&lt;connectionName&gt;:Runtime</c> and the maintenance role as <c>Postgres:Roles:&lt;connectionName&gt;:Maintenance</c>
/// (05 §4); the factory then starts the app, whose start runs its
/// <see cref="IDatabaseMigrator{TContext}"/> once, which migrates, grants the runtime role and checks row-level security (05 §9). The
/// migrator runs in <see cref="IHostedLifecycleService.StartingAsync"/> of a service the factory registers after the app's own, so before
/// any hosted service of the app starts, such as the audit sealer, and after the <see cref="IHostedLifecycleService.StartingAsync"/> of an
/// app's service registered before it. The app itself never connects as the migrator. Docker must be running. The app runs in the
/// Development environment, with the directory of <typeparamref name="TEntryPoint"/>'s assembly as its content root. Tests isolate their data by a tenant of their own
/// (<see cref="NewTenant"/>), not by cleaning the database; tests of what is not tenant-scoped run in the collection
/// <see cref="YafCollections.Global"/>.
/// <para>
/// Each factory generates a random 256-bit key for every purpose of <see cref="KeyPurposes.All"/>, under the key id <c>test</c>, and gives
/// the app each as <c>Encryption:Keys:&lt;purpose&gt;:test</c> and <c>Encryption:Current:&lt;purpose&gt;</c> (15 §3.2), so every ring a
/// component requires has a current key. The keys live only in the factory's memory; another factory, or another run, gets others. They
/// are the app's least significant configuration source: a key or a current key id the app's own configuration sets wins.
/// </para>
/// <para>
/// Starting the app throws <see cref="InvalidOperationException"/> when its environment is Production. An in-process request runs with
/// the execution context the app derives from its token, as for any caller; a request without a token runs as anonymous.
/// <see cref="SeedAsync"/> runs a test's own work under a tenant and actor. Every security event the app records is in
/// <see cref="SecurityEvents"/>; its log records, spans and metrics are in <see cref="Logs"/>, <see cref="Spans"/> and
/// <see cref="Metrics"/>.
/// </para>
/// <para>
/// The app gets <c>Messaging:Transport</c> <c>InMemory</c> and <c>Messaging:Topology</c> <c>Provision</c>, so that its messages stay in its
/// process; <see cref="Messaging"/> reads and drives them.
/// </para>
/// <para>
/// The factory lifts the rate limits (15 §3.2): it sets <c>RateLimiting:PerPrincipal:PermitsPerMinute</c>,
/// <c>RateLimiting:PerAddress:PermitsPerMinute</c> and <c>RateLimiting:FailedCredentials:PermitsPerMinute</c> to 1 000 000, after the
/// app's own sources, so that the tests of a shared app are not limited by each other. A test that needs a limit sets the key in a host
/// of its own, built with <see cref="WebApplicationFactory{TEntryPoint}.WithWebHostBuilder"/>, whose source comes later and wins.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// public sealed class CatalogApp() : YafWebApplicationFactory&lt;Program, CatalogDbContext&gt;("catalog");
///
/// public sealed class SessionEndpointsTests(CatalogApp app) : IClassFixture&lt;CatalogApp&gt;
/// {
///     [Fact]
///     public async Task GetSession_Unknown_Is404Problem()
///     {
///         var tenant = app.NewTenant();
///         await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
///         {
///             // add the test's data through services.GetRequiredService&lt;CatalogDbContext&gt;() …
///         });
///         using var client = app.CreateClient();
///         // …
///     }
/// }
/// </code>
/// </example>
/// <param name="connectionName">The name of the app's connection string, as passed to <c>AddYafPostgres</c>.</param>
public partial class YafWebApplicationFactory<TEntryPoint, TDbContext>(string connectionName) : WebApplicationFactory<TEntryPoint>, IAsyncLifetime
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    // 15 §3.2: a large value, not a switch.
    private static readonly KeyValuePair<string, string?>[] s_liftedLimits =
    [
        KeyValuePair.Create<string, string?>("RateLimiting:PerPrincipal:PermitsPerMinute", "1000000"),
        KeyValuePair.Create<string, string?>("RateLimiting:PerAddress:PermitsPerMinute", "1000000"),
        KeyValuePair.Create<string, string?>("RateLimiting:FailedCredentials:PermitsPerMinute", "1000000"),
    ];

    private readonly YafPostgreSqlFixture _postgres = new();
    private readonly RecordingSink _securityEvents = new();
    private readonly ConcurrentDictionary<TenantId, byte> _issuedTenants = new();
    private readonly Dictionary<string, string?> _keys = KeyPurposes.All
        .SelectMany(purpose => new[]
        {
            KeyValuePair.Create<string, string?>($"Encryption:Keys:{purpose}:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>($"Encryption:Current:{purpose}", "test"),
        })
        .ToDictionary(StringComparer.Ordinal);
    private YafTestDatabase? _database;

    /// <summary>Gets the clock the app reads instead of its own <see cref="TimeProvider"/>; a test moves it by hand.</summary>
    public TestClock Clock { get; } = new();

    /// <summary>Gets the security events the app recorded so far, in the order it recorded them (09 §8); a copy, taken at each read.</summary>
    /// <remarks>The factory registers an <see cref="ISecurityEventSink"/> that collects them, so they reach it through the recorder of
    /// <c>AddYafInfrastructure</c>, which <c>AddYafPostgres</c> registers.</remarks>
    public IReadOnlyList<SecurityEvent> SecurityEvents => [.. _securityEvents.Events];

    /// <summary>Gets the collector of the app's log records, from <see cref="LogLevel.Debug"/> up whatever the app's own log levels, from
    /// every category (15 §3.2); assert on it with <see cref="LogAssert.ContainsNo"/>.</summary>
    /// <remarks>Reading it starts the app.</remarks>
    public FakeLogCollector Logs => Services.GetFakeLogCollector();

    /// <summary>Gets the spans of the <c>YAF.*</c> activity sources that ended in this app's requests or in <see cref="SeedAsync"/>, in
    /// the order they ended (15 §3.2); a copy, taken at each read.</summary>
    /// <remarks>Activity sources are shared by the whole process, so a span the app starts outside a request or <see cref="SeedAsync"/> is
    /// not attributed to it and not listed; neither is a span of another source, such as ASP.NET Core's or Npgsql's. Reading it starts the
    /// app.</remarks>
    public IReadOnlyList<Activity> Spans => Services.GetRequiredService<SpanCollector>().Spans;

    /// <summary>Gets the measurements of the <c>YAF.*</c> meters the app created through its <see cref="IMeterFactory"/> (15 §3.2).</summary>
    /// <remarks>Reading it starts the app.</remarks>
    public MetricsCollector Metrics => Services.GetRequiredService<MetricsCollector>();

    /// <summary>Returns a tenant no other call returned, so that a test's data is its own.</summary>
    /// <returns>A new tenant id.</returns>
    public TenantId NewTenant()
    {
        var tenant = TenantId.New();
        _issuedTenants.TryAdd(tenant, 0);
        return tenant;
    }

    // Every tenant NewTenant returned so far, a copy; the cross-tenant request suite counts a UUID inside a security event as a tenant
    // only when it knows it. Thread-safe: the tests of a collection share one factory, and collections run in parallel.
    internal IReadOnlyCollection<TenantId> IssuedTenants => [.. _issuedTenants.Keys];

    /// <summary>
    /// Runs <paramref name="seed"/> in a new scope of the app whose execution context has <paramref name="tenant"/>, <paramref name="actor"/>,
    /// origin <c>test</c> and a new correlation id, so that what it stores goes through the app's own services as the runtime role, under
    /// that tenant's row-level security (15 §3.2).
    /// </summary>
    /// <param name="tenant">The tenant the work is for.</param>
    /// <param name="actor">The principal the work acts as.</param>
    /// <param name="seed">The work, given the scope's services; it saves what it stores itself.</param>
    /// <returns>A task that completes when <paramref name="seed"/> has and the scope is disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="actor"/> or <paramref name="seed"/> is <see langword="null"/>.</exception>
    public async Task SeedAsync(TenantId tenant, Principal actor, Func<IServiceProvider, Task> seed)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(seed);
        Services.GetRequiredService<SpanCollector>().Track();
        var scope = Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = new ExecutionContextSeed(tenant, actor, null, CorrelationId.New(), "test");
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(context))
            {
                await seed(scope.ServiceProvider).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Starts the container, creates the app's database and its three logins, and starts the app, which runs its migrator for
    /// <typeparamref name="TDbContext"/> as it starts, before its hosted services. xUnit calls this once, before the first test that uses the
    /// factory.</summary>
    /// <returns>A task that completes when the schema is in place.</returns>
    /// <exception cref="InvalidOperationException">The app's environment is Production, or its migrator failed.</exception>
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync().ConfigureAwait(false);
        _database = await _postgres.CreateDatabaseWithRolesAsync("app").ConfigureAwait(false);

        // Reading Services builds and starts the app; its start runs the migrator.
        _ = Services;
    }

    /// <summary>Stops the app and removes the container. xUnit calls this once, after the last test that uses the factory.</summary>
    /// <returns>A task that completes when both are gone.</returns>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        await _postgres.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Points the app at the factory's database, clock, test issuer (<see cref="Auth"/>), generated keys and in-memory transport, collects its security events, logs,
    /// spans and metrics, sets its content root, runs its migrator as it starts, and refuses the Production environment. A derived factory
    /// that overrides this calls the base method.</summary>
    /// <param name="builder">The app's web host builder.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Explicit, not WebApplicationFactory's search, which falls back to a *.sln file that a .slnx repository lacks (research §9).
        builder.UseContentRoot(Path.GetDirectoryName(typeof(TEntryPoint).Assembly.Location)!);
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create($"ConnectionStrings:{connectionName}", _database?.RuntimeConnectionString),
            KeyValuePair.Create($"ConnectionStrings:{connectionName}-migrator", _database?.MigratorConnectionString),
            KeyValuePair.Create($"Postgres:Roles:{connectionName}:Runtime", _database?.RuntimeRole),
            KeyValuePair.Create($"ConnectionStrings:{connectionName}-maintenance", _database?.MaintenanceConnectionString),
            KeyValuePair.Create($"Postgres:Roles:{connectionName}:Maintenance", _database?.MaintenanceRole),
            .. AuthConfiguration(),
            .. MessagingConfiguration(),
            .. s_liftedLimits,
        ]));

        // Also as settings, which the app sees while its Program runs: AddAuthentication decides on its bearer schemes from them there, and
        // AddYafMessaging is called there.
        foreach (var (key, value) in AuthConfiguration().Concat(MessagingConfiguration()))
        {
            builder.UseSetting(key, value);
        }

        // First, so that every source of the app, read before or after this one, overrides a generated key.
        builder.ConfigureAppConfiguration(configuration => configuration.Sources.Insert(0, new MemoryConfigurationSource { InitialData = _keys }));
        builder.ConfigureServices((context, _) =>
        {
            if (context.HostingEnvironment.IsProduction())
            {
                throw new InvalidOperationException("YAF.Testing.Integration does not start an app in the Production environment.");
            }
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(Clock.TimeProvider);
            services.AddSingleton<ISecurityEventSink>(_securityEvents);
            services.AddHostedService<MigrationAtStart>();
            AddTestAuth(services);
            services.AddFakeLogging();
            services.AddLogging(logging => logging.AddFilter<FakeLoggerProvider>(null, LogLevel.Debug));
            services.AddSingleton<SpanCollector>();
            services.AddSingleton(provider => new MetricsCollector(
                provider.GetRequiredService<IMeterFactory>(), provider.GetRequiredService<TimeProvider>()));

            // The app builds its pipeline before its first request: both collectors start then, so they miss none of its telemetry.
            services.AddSingleton<IStartupFilter>(provider =>
            {
                _ = provider.GetRequiredService<MetricsCollector>();
                return provider.GetRequiredService<SpanCollector>();
            });
        });
    }

    // Runs the migrator before every hosted service of the app starts: the host runs each StartingAsync before any StartAsync, and a
    // StartingAsync that throws aborts the start (plan 0024, research §4).
    private sealed class MigrationAtStart(IServiceScopeFactory scopes) : IHostedLifecycleService
    {
        public async Task StartingAsync(CancellationToken cancellationToken)
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator<TDbContext>>().MigrateAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // The sink behind SecurityEvents; requests write to it concurrently.
    private sealed class RecordingSink : ISecurityEventSink
    {
        public ConcurrentQueue<SecurityEvent> Events { get; } = new();

        public void Write(SecurityEvent securityEvent) => Events.Enqueue(securityEvent);
    }
}
