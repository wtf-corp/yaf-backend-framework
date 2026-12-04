using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CountSessionsAcrossTenants;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Elevation;

// The operator report that counts the sessions of every tenant inside a cross-tenant elevation (16 §3, 04 §7, 09 §1 S7). What it counts is
// not tenant-scoped, so the tests run in the global collection, on a host and a database of their own (15 §3.2): the class takes the
// Catalog API as a class fixture, so it gets an instance of its own, not the one the tenant-isolated collection shares. A collection
// definition of its own would be another public type, which CA1515 refuses in a test project.
[Trait("Category", "Docker")]
[Collection(YafCollections.Global)]
public sealed class ElevationTests : IClassFixture<CatalogApiHost>
{
    private const string Route = "/api/v1/sessions/count-across-tenants";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _operator = UserId.New();

    public ElevationTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        var crossTenant = _app.Services.GetRequiredService<ICapabilityProvider>().Find("yaf", "cross-tenant")!;
        _app.Auth.User(_operator).InTenant(_tenant).With(crossTenant);
    }

    [Fact]
    [Control("S7")]
    public async Task Count_WithCrossTenant_CountsEveryTenantsSessionsAsync()
    {
        using var client = _app.CreateClient().As(_operator, _tenant);
        var before = await CountAsync(client).ConfigureAwait(true);

        await CreateSessionInANewTenantAsync().ConfigureAwait(true);
        await CreateSessionInANewTenantAsync().ConfigureAwait(true);

        (await CountAsync(client).ConfigureAwait(true)).Should().Be(before + 2);
    }

    [Fact]
    [Control("S7")]
    public async Task Count_WithoutThePermission_Is403Async()
    {
        var organiser = UserId.New();
        _app.Auth.User(organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
        using var client = _app.CreateClient().As(organiser, _tenant);

        using var response = await client.GetAsync(new Uri(Route, UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [Control("S7")]
    public async Task Count_RecordsElevationStartedAndEndedAsync()
    {
        using var client = _app.CreateClient().As(_operator, _tenant);

        await CountAsync(client).ConfigureAwait(true);

        var elevation = _app.SecurityEvents
            .Where(e => e.Actor?.UserId == _operator && e.Type.StartsWith("elevation.", StringComparison.Ordinal))
            .ToList();
        elevation.Select(e => e.Type).Should().Equal(SecurityEventTypes.ElevationStarted, SecurityEventTypes.ElevationEnded);
        elevation.Should().AllSatisfy(e =>
        {
            e.Tenant.Should().Be(_tenant);
            e.Resource.Should().Be("yaf:cross-tenant");
            e.Reason.Should().Be("operator report: count the sessions of every tenant");
        });
    }

    private async Task<int> CountAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri(Route, UriKind.Relative), _ct).ConfigureAwait(true);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<CountSessionsAcrossTenantsResponse>(_ct).ConfigureAwait(true))!.Count;
    }

    // An organiser of a tenant of its own creates one session there, through the API.
    private async Task CreateSessionInANewTenantAsync()
    {
        var tenant = _app.NewTenant();
        var organiser = UserId.New();
        _app.Auth.User(organiser).InTenant(tenant).With(Capabilities.Sessions["manage"]);
        using var client = _app.CreateClient().As(organiser, tenant);

        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Event storming", 12, "workshop", 120m, "EUR"), _ct)
            .ConfigureAwait(true);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
    }
}
