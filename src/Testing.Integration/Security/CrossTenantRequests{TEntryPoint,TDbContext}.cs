using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The cross-tenant request suite (<c>15</c> §5; <c>09</c> §2, API1): every tenant-scoped endpoint of the factory's app, found from its
/// routes, is sent four requests that name the wrong tenant, each by a user who holds every permission of those endpoints in a tenant of
/// their own. Each must be refused before the handler, with the framework's error, and no row of the app's tables may change.
/// </summary>
/// <remarks>
/// A tenant-scoped endpoint needs a permission, from its request's <c>[RequiresPermission]</c> or declared by hand. The four requests:
/// no tenant (<c>core.authorization.forbidden</c>), a tenant id that is not a UUID (<c>core.tenant.malformed</c>), a tenant in which the
/// user holds no grant (<c>core.authorization.forbidden</c>), and the user's tenant with another tenant in the address
/// (<c>core.tenant.mismatch</c>). The other tenant goes in the route value <c>TenantResolution:RouteParameter</c> where the route has
/// one, in the query parameter of that name otherwise, which the framework checks alike; an endpoint with
/// <see cref="Http.Authorization.CrossTenantAttribute"/> is left out of that request. The suite sends the tenant in the header
/// <c>TenantResolution:Header</c>, and refuses to run for another source. The tables are read before and after, in the scope of the
/// tenants the requests named.
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the app under test.</typeparam>
/// <typeparam name="TDbContext">The app's context.</typeparam>
/// <example>
/// <code>
/// public sealed class CatalogCrossTenantRequests(CatalogApiHost host) : CrossTenantRequests&lt;Program, CatalogDbContext&gt;(host), IClassFixture&lt;CatalogApiHost&gt;;
/// </code>
/// </example>
public abstract class CrossTenantRequests<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const string RouteValue = "00000000-0000-7000-8000-000000000001";
    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the requests are sent to.</param>
    protected CrossTenantRequests(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>A request without a tenant is refused with <c>403</c> <c>core.authorization.forbidden</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoTenantIsRefused() => RefusedAsync((_, _) => (null, null), AuthorizationErrors.Forbidden);

    /// <summary>A request whose tenant id is not a UUID is refused with <c>400</c> <c>core.tenant.malformed</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task MalformedTenantIsRefused() => RefusedAsync((_, _) => ("not-a-tenant", null), HttpErrors.MalformedTenant);

    /// <summary>A request in a tenant where the user holds no grant is refused with <c>403</c> <c>core.authorization.forbidden</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ForeignTenantIsRefused() => RefusedAsync((_, other) => (other, null), AuthorizationErrors.Forbidden);

    /// <summary>A request whose address names another tenant than its own is refused with <c>400</c> <c>core.tenant.mismatch</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task RouteTenantMismatchIsRefused() => RefusedAsync((own, other) => (own, other), HttpErrors.TenantMismatch);

    // Sends the request to every endpoint, with the tenant and the address tenant that choose gives for the user's own tenant and another.
    private async Task RefusedAsync(Func<string, string, (string? Tenant, string? AddressTenant)> choose, ErrorDescriptor expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var settings = _factory.Services.GetRequiredService<IOptions<TenantResolutionOptions>>().Value;
        if (settings.Source != TenantSource.Header)
        {
            throw new InvalidOperationException($"CrossTenantRequests sends the tenant in a header; the app reads it from {settings.Source}.");
        }

        var endpoints = EndpointList.TenantScoped(_factory.Services);
        if (endpoints.Count == 0)
        {
            throw new YafAssertionException("The app has no tenant-scoped endpoint: no route endpoint needs a permission.");
        }

        var (user, own, other) = (UserId.New(), _factory.NewTenant(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, own, endpoints.Select(Grant).Distinct());
        var (tenant, addressTenant) = choose(Text(own), Text(other));
        var before = await RowsAsync(own, other, ct).ConfigureAwait(false);

        List<string> failures = [];
        using var client = _factory.CreateClient().As(user);
        foreach (var endpoint in endpoints.Where(endpoint => addressTenant is null || !endpoint.CrossTenant))
        {
            var path = Path(endpoint, settings.RouteParameter, addressTenant);
            using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), new Uri(path, UriKind.Relative));
            if (tenant is not null)
            {
                request.Headers.Add(settings.Header, tenant);
            }

            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var code = await CodeAsync(response, ct).ConfigureAwait(false);
            if (code != expected.Code)
            {
                failures.Add($"{endpoint.Method} {path}: expected {expected.Code}, got {(int)response.StatusCode} with code '{code}'.");
            }
        }

        if (await RowsAsync(own, other, ct).ConfigureAwait(false) != before)
        {
            failures.Add("A row of the app's tables changed.");
        }

        if (failures.Count > 0)
        {
            throw new YafAssertionException(string.Join('\n', failures));
        }
    }

    private static PermissionGrant Grant(EndpointList.Entry endpoint)
    {
        var permission = endpoint.Permission;
        return new PermissionGrant(permission.Feature, permission.Permission);
    }

    private static string Text(TenantId tenant) => tenant.Value.ToString("D", CultureInfo.InvariantCulture);

    // The route with a fixed id in each of its parameters, and the address tenant in its own route value or, without one, in the query.
    private string Path(EndpointList.Entry endpoint, string tenantParameter, string? addressTenant)
    {
        var values = new RouteValueDictionary();
        foreach (var parameter in endpoint.Route.Parameters.Where(parameter => parameter.Name != tenantParameter))
        {
            values[parameter.Name] = parameter.ParameterPolicies.Any(policy => policy.Content is "int" or "long") ? "1" : RouteValue;
        }

        if (addressTenant is not null)
        {
            values[tenantParameter] = addressTenant;
        }

        return _factory.Services.GetRequiredService<TemplateBinderFactory>().Create(endpoint.Route).BindValues(values)
            ?? throw new InvalidOperationException($"No address could be made for the route '{endpoint.Route.RawText}'.");
    }

    // One fingerprint per table of the context, read in the scope of both tenants: a request names one of them, or none and can write in none.
    private async Task<string> RowsAsync(TenantId own, TenantId other, CancellationToken ct)
    {
        var scope = _factory.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var seed = new ExecutionContextSeed(own, Principal.System("cross-tenant request suite"), null, CorrelationId.New(), "test")
            {
                AdditionalTenants = new HashSet<TenantId> { other },
            };
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
                var sql = db.GetService<ISqlGenerationHelper>();
                var rows = new StringBuilder();
                foreach (var table in db.Model.GetEntityTypes().Where(type => type.GetTableName() is not null)
                    .Select(type => sql.DelimitIdentifier(type.GetTableName()!, type.GetSchema())).Distinct())
                {
                    var query = "SELECT md5(coalesce(string_agg(t::text, ',' ORDER BY t::text), '')) AS \"Value\" FROM " + table + " AS t";
                    var fingerprint = await db.Database.SqlQueryRaw<string>(query).SingleAsync(ct).ConfigureAwait(false);
                    rows.Append(table).Append('=').Append(fingerprint).Append('\n');
                }

                return rows.ToString();
            }
        }
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            using var problem = JsonDocument.Parse(body);
            return problem.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
