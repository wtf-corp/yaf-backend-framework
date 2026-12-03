using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;

namespace YAF.Testing.Integration;

/// <summary>
/// Starts the app of <typeparamref name="TEntryPoint"/> in memory over a PostgreSQL database of its own, with the migrations of
/// <typeparamref name="TDbContext"/> applied, and a test clock in place of the app's <see cref="TimeProvider"/> (15 §3.2).
/// </summary>
/// <typeparam name="TEntryPoint">A type in the app's assembly, usually its <c>Program</c>; the app starts through that assembly's entry
/// point.</typeparam>
/// <typeparam name="TDbContext">The app's context, registered with <c>AddYafPostgres</c>; its migrations create the schema.</typeparam>
/// <remarks>
/// <see cref="InitializeAsync"/> starts a container through <see cref="YafPostgreSqlFixture"/>, creates a database, sets
/// <c>ConnectionStrings:&lt;connectionName&gt;</c> to it, starts the app and applies the context's migrations once with
/// <c>MigrateAsync</c>. Docker must be running. The app runs in the Development environment, with the directory of
/// <typeparamref name="TEntryPoint"/>'s assembly as its content root. Tests isolate their data by a tenant of their own
/// (<see cref="NewTenant"/>), not by cleaning the database.
/// <para>
/// Starting the app throws <see cref="InvalidOperationException"/> when its environment is Production. Unless the app registered its own,
/// each scope gets an execution context accessor that starts with no context. An in-process request runs with the context that
/// <see cref="ActAs"/> set; before any call it has none, so work that needs one fails closed.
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
    private readonly YafPostgreSqlFixture _postgres = new();
    private string? _connectionString;

    /// <summary>Gets the clock the app reads instead of its own <see cref="TimeProvider"/>; a test moves it by hand.</summary>
    public TestClock Clock { get; } = new();

    /// <summary>Returns a tenant no other call returned, so that a test's data is its own.</summary>
    /// <returns>A new tenant id.</returns>
    public TenantId NewTenant() => TenantId.New();

    /// <summary>Starts the container, creates the app's database, starts the app and applies the migrations of
    /// <typeparamref name="TDbContext"/>. xUnit calls this once, before the first test that uses the factory.</summary>
    /// <returns>A task that completes when the schema is in place.</returns>
    /// <exception cref="InvalidOperationException">The app's environment is Production.</exception>
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync().ConfigureAwait(false);
        _connectionString = await _postgres.CreateDatabaseAsync("app").ConfigureAwait(false);
        var scope = Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            await scope.ServiceProvider.GetRequiredService<TDbContext>().Database.MigrateAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Stops the app and removes the container. xUnit calls this once, after the last test that uses the factory.</summary>
    /// <returns>A task that completes when both are gone.</returns>
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        await _postgres.DisposeAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Points the app at the factory's database, clock and test issuer (<see cref="Auth"/>), sets its content root, and refuses
    /// the Production environment. A derived factory that overrides this calls the base method.</summary>
    /// <param name="builder">The app's web host builder.</param>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Explicit, not WebApplicationFactory's search, which falls back to a *.sln file that a .slnx repository lacks (research §9).
        builder.UseContentRoot(Path.GetDirectoryName(typeof(TEntryPoint).Assembly.Location)!);
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            [KeyValuePair.Create($"ConnectionStrings:{connectionName}", _connectionString), .. AuthConfiguration()]));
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
            AddRequestContext(services);
            AddTestAuth(services);
        });
    }
}
