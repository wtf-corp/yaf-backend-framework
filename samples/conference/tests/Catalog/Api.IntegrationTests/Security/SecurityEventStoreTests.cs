using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Security;

// The catalog stores its security events in yaf_security_events (05 §8; 09 §8; plan 0023, Q4, T68): a hosted writer inserts what the
// requests queued, every second of the app's clock. The table is shared across tenants and has no row-level security, so what the tests
// read is not tenant-scoped, and one of them elevates across tenants. They therefore run in the global collection, on a host and a
// database of their own (15 §3.2), as ElevationTests do, and move that host's clock, up to ten seconds a test, while they wait for the
// writer. The rows are read with SQL, by the test's user as actor.
[Trait("Category", "Docker")]
[Collection(YafCollections.Global)]
[Control("S10")]
public sealed class SecurityEventStoreTests(CatalogApiHost app) : IClassFixture<CatalogApiHost>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app = app;
    private readonly TenantId _tenant = app.NewTenant();

    [Fact]
    public async Task DeniedRequest_IsStoredAsAuthzDeniedAsync()
    {
        var user = UserId.New();
        _app.Auth.User(user).InTenant(_tenant);
        using var client = _app.CreateClient().As(user, _tenant);

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Denied", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // The tenant is refused before it is trusted, so the event names none.
        await StoredAsync(user, rows => rows.Should().Equal($"{SecurityEventTypes.AuthzDenied} - {nameof(SecurityEventOutcome.Denied)}"))
            .ConfigureAwait(true);
    }

    [Fact]
    public async Task CrossTenantCount_StoresElevationStartedAndEndedAsync()
    {
        var user = UserId.New();
        var crossTenant = _app.Services.GetRequiredService<ICapabilityProvider>().Find("yaf", "cross-tenant")!;
        _app.Auth.User(user).InTenant(_tenant).With(crossTenant);
        using var client = _app.CreateClient().As(user, _tenant);

        using var response = await client.GetAsync(new Uri("/api/v1/sessions/count-across-tenants", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await StoredAsync(
                user,
                rows => rows.Should().Contain(
                [
                    $"{SecurityEventTypes.ElevationStarted} {_tenant.Value} {nameof(SecurityEventOutcome.Success)}",
                    $"{SecurityEventTypes.ElevationEnded} {_tenant.Value} {nameof(SecurityEventOutcome.Success)}",
                ]))
            .ConfigureAwait(true);
    }

    // Moves the app's clock a second at a time, so that the writer runs, until the user's rows, each as type, tenant and outcome, pass check.
    private Task StoredAsync(UserId user, Action<IReadOnlyList<string>> check) => Eventually.Async(
        async () =>
        {
            _app.Clock.Advance(TimeSpan.FromSeconds(1));
            check(await RowsAsync(user).ConfigureAwait(true));
        },
        TimeSpan.FromSeconds(10),
        _ct);

    private async Task<IReadOnlyList<string>> RowsAsync(UserId user)
    {
        IReadOnlyList<string> rows = [];
        var actor = $"user:{user.Value}";
        await _app.SeedAsync(_tenant, Principal.User(user), async services =>
                rows = await services.GetRequiredService<CatalogDbContext>().Database
                    .SqlQuery<string>($"SELECT type || ' ' || coalesce(tenant_id::text, '-') || ' ' || outcome AS \"Value\" FROM yaf_security_events WHERE actor = {actor}")
                    .ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return rows;
    }
}
