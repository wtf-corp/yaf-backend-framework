using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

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
        var tenant = app.NewTenant();
        var organiser = UserId.New();
        app.Auth.User(organiser).InTenant(tenant).With(Capabilities.Sessions.All);
        var session = await CreateSessionAsync(app, tenant, organiser).ConfigureAwait(true);

        // The sealer runs at start and then once per interval. A seal of the change made after the start means that a later run sealed it,
        // so the start run had ended and would have logged its failure, or that the start run found the tables and sealed it.
        await Eventually.Async(
                async () =>
                {
                    app.Clock.Advance(new AuditOptions().SealInterval);
                    (await SealsAsync(app, tenant, organiser, session).ConfigureAwait(true)).Should().BeGreaterThanOrEqualTo(1);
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

    private async Task<SessionId> CreateSessionAsync(CatalogApiHost app, TenantId tenant, UserId organiser)
    {
        using var client = app.CreateClient().As(organiser, tenant);
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Audited", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    // The count of seals of the session's audit rows, as the tenant reads them with SQL under row-level security.
    private async Task<int> SealsAsync(CatalogApiHost app, TenantId tenant, UserId organiser, SessionId session)
    {
        var seals = 0;
        await app.SeedAsync(tenant, Principal.User(organiser), async services =>
                seals = await services.GetRequiredService<CatalogDbContext>().Database
                    .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_audit_seals s JOIN yaf_audit a ON a.id = s.audit_id AND a.occurred_at = s.occurred_at WHERE a.entity_id = {session.Value}")
                    .SingleAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return seals;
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
