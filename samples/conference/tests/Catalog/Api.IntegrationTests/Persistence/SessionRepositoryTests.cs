using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Repositories;
using YAF.Testing;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The catalog's migrations create its schema in a database of the test's own (05 §9); the repository stores a session there and a new
// scope reads it back. The test saves the context as the unit of work does; the repository never saves.
[Trait("Category", "Docker")]
public sealed class SessionRepositoryTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly DateTimeOffset s_start = new(2027, 3, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    #region repository-test
    [Fact]
    public async Task Add_ThenFind_RestoresTheSessionAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync("catalog_sessions").ConfigureAwait(true);
        var price = new Money(120m, Currency.FromCode("EUR").ShouldSucceed());
        var schedule = Period.Create(s_start, s_start.AddHours(3)).ShouldSucceed();
        var session = Session.Create(SessionId.New(), "Event storming", 12, SessionFormat.Workshop, price, schedule).ShouldSucceed();
        using (var scope = new CatalogScope(connectionString, _tenant))
        {
            await scope.Context.Database.MigrateAsync(_ct).ConfigureAwait(true);
            await scope.Repository.AddAsync(session, _ct).ConfigureAwait(true);
            await scope.Context.SaveChangesAsync(_ct).ConfigureAwait(true);
        }

        using var later = new CatalogScope(connectionString, _tenant);

        var found = await later.Repository.FindAsync(session.Id, _ct).ConfigureAwait(true);

        found.Should().BeEquivalentTo(new { session.Id, session.Title, session.Capacity, session.Status, session.Format, session.Price, session.Schedule });
    }
    #endregion

    // What one unit of work sees: the catalog registered as the service registers it, for one tenant.
    private sealed class CatalogScope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public CatalogScope(string connectionString, TenantId tenant)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:catalog", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.AddCatalogApplication();
            builder.AddCatalogInfrastructure();
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = _scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            Repository = new SessionRepository(Context, _scope.ServiceProvider.GetRequiredService<IAggregateTracker>());
        }

        public CatalogDbContext Context { get; }

        public SessionRepository Repository { get; }

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }
}
