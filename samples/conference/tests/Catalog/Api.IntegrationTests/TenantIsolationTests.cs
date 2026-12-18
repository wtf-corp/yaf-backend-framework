using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;
using YAF.Testing;
using YAF.Testing.Integration.Auth;
using YAF.Testing.Integration.Security;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests;

// The catalog's tenant isolation (18 §2 row M4, exit; 16 §3; 09 §5, §8; 05 §11): a session of one tenant does not exist for another, every
// tenant-owned table is under row-level security, the runtime role without the tenant setting sees no row, and a denial, an elevation and
// the use of a privileged permission each leave their security event. Each test acts in tenants of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class TenantIsolationTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _organiser = UserId.New();

    [Fact]
    [Control("S4")]
    public async Task GetSession_OfAnotherTenant_Is404Async()
    {
        var id = await CreateSessionAsync().ConfigureAwait(true);
        var (stranger, other) = (UserId.New(), app.NewTenant());
        app.Auth.User(stranger).InTenant(other).With(Capabilities.Sessions.All);
        using var client = app.CreateClient().As(stranger, other);

        using var response = await client.GetAsync(new Uri($"/api/v1/sessions/{id}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.NotFound.Code);
    }

    [Fact]
    [Control("S4")]
    public Task TenantTables_AreUnderRowLevelSecurityAsync() =>
        app.SeedAsync(_tenant, Principal.User(_organiser), services =>
            RowLevelSecurityAssert.AllTenantTablesProtectedAsync(services.GetRequiredService<CatalogDbContext>(), _ct));

    // The outbox holds the tenant's integration messages, so its table is under the same policy as the catalog's own (06 §3; 05 §4).
    [Fact]
    [Control("S4")]
    public async Task Outbox_IsUnderTheTenantPolicyAsync()
    {
        var connection = new NpgsqlConnection(app.Services.GetRequiredService<IConfiguration>().GetConnectionString("catalog"));
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_class c JOIN pg_policies p ON p.tablename = c.relname AND p.policyname = 'yaf_tenant' "
                + "WHERE c.relname = 'yaf_outbox' AND c.relrowsecurity AND c.relforcerowsecurity",
                connection);
            await using (command.ConfigureAwait(true))
            {
                (await command.ExecuteScalarAsync(_ct).ConfigureAwait(true)).Should().Be(1L);
            }
        }
    }

    // A seat is a child row of its session and carries the session's tenant (05 §4; 16 §3).
    [Fact]
    [Control("S4")]
    public async Task Seat_OfAnotherTenant_IsInvisibleAsync()
    {
        var session = Session.Create(SessionId.New(), "Event storming", 12, SessionFormat.Workshop, NoCharge()).ShouldSucceed();
        session.Publish().ShouldSucceed();
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();
        var seat = session.Seats[0].Id.Value;
        await app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        var (ownSees, otherSees) = (false, true);

        await app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            ownSees = await SeesAsync(services, seat).ConfigureAwait(true)).ConfigureAwait(true);
        await app.SeedAsync(app.NewTenant(), Principal.User(UserId.New()), async services =>
            otherSees = await SeesAsync(services, seat).ConfigureAwait(true)).ConfigureAwait(true);

        ownSees.Should().BeTrue();
        otherSees.Should().BeFalse();
    }

    [Fact]
    [Control("S2")]
    [Control("S4")]
    public async Task RawSql_AsTheRuntimeRole_SeesNoSessionAsync()
    {
        await CreateSessionAsync().ConfigureAwait(true);
        var configuration = app.Services.GetRequiredService<IConfiguration>();
        var connection = new NpgsqlConnection(configuration.GetConnectionString("catalog"));
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = new NpgsqlCommand("SELECT current_user::text, (SELECT count(*) FROM sessions)", connection);
            await using (command.ConfigureAwait(true))
            {
                var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                await using (reader.ConfigureAwait(true))
                {
                    await reader.ReadAsync(_ct).ConfigureAwait(true);

                    reader.GetString(0).Should().Be(configuration["Postgres:Roles:catalog:Runtime"]);
                    reader.GetInt64(1).Should().Be(0);
                }
            }
        }
    }

    [Fact]
    public async Task CreateSession_WithoutThePermission_RecordsAuthzDeniedAsync()
    {
        var viewer = UserId.New();
        app.Auth.User(viewer).InTenant(_tenant).With(Capabilities.Sessions["view"]);
        using var client = app.CreateClient().As(viewer, _tenant);

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", NewSession(), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        EventsOf(viewer).Should().Contain(SecurityEventTypes.AuthzDenied);
    }

    [Fact]
    public async Task CountAcrossTenants_RecordsTheElevationAsync()
    {
        var crossTenant = app.Services.GetRequiredService<ICapabilityProvider>().Find("yaf", "cross-tenant")!;
        app.Auth.User(_organiser).InTenant(_tenant).With(crossTenant);
        using var client = app.CreateClient().As(_organiser, _tenant);

        using var response = await client.GetAsync(new Uri("/api/v1/sessions/count-across-tenants", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        EventsOf(_organiser).Where(type => type.StartsWith("elevation.", StringComparison.Ordinal)).Should()
            .Equal(SecurityEventTypes.ElevationStarted, SecurityEventTypes.ElevationEnded);
    }

    [Fact]
    public async Task PublishSession_RecordsThePrivilegedUseAsync()
    {
        var id = await CreateSessionAsync().ConfigureAwait(true);
        using var client = app.CreateClient().As(_organiser, _tenant);

        using var response = await client.PostAsync(new Uri($"/api/v1/sessions/{id}/publish", UriKind.Relative), null, _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        app.SecurityEvents.Should().ContainSingle(e => e.Actor != null && e.Actor.UserId == _organiser
            && e.Type == SecurityEventTypes.AuthzPrivilegedUsed && e.Reason == "sessions:publish");
    }

    private static Money NoCharge() => new(0m, Currency.FromCode("EUR").ShouldSucceed());

    private Task<bool> SeesAsync(IServiceProvider services, Guid seat) =>
        services.GetRequiredService<CatalogDbContext>().Set<SeatData>().AnyAsync(row => row.Id == seat, _ct);

    private static CreateSessionCommand NewSession() => new("Event storming", 12, "workshop", 120m, "EUR");

    // The organiser, granted every sessions permission in the test's tenant, creates a session there through the API.
    private async Task<SessionId> CreateSessionAsync()
    {
        app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
        using var client = app.CreateClient().As(_organiser, _tenant);
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", NewSession(), _ct).ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private List<string> EventsOf(UserId user) =>
        [.. app.SecurityEvents.Where(e => e.Actor?.UserId == user).Select(e => e.Type)];

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
