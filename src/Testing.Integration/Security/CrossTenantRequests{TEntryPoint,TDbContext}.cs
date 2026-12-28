using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing.Integration.Auth;
using Xunit;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The cross-tenant request suite (<c>15</c> §5; <c>09</c> §2, API1): every tenant-scoped endpoint of the factory's app, found from its
/// routes, is sent four requests that name the wrong tenant, each by a user who holds every permission of those endpoints in a tenant of
/// their own. Each must be refused before the handler, with the framework's error, and no row of the app's tables may change, except rows
/// the refusals append to the security events table, which name only the suite's tenants, and the rows of the leases table.
/// </summary>
/// <remarks>
/// A tenant-scoped endpoint needs a permission, from its request's <c>[RequiresPermission]</c> or declared by hand. The four requests:
/// no tenant (<c>core.authorization.forbidden</c>), a tenant id that is not a UUID (<c>core.tenant.malformed</c>), a tenant in which the
/// user holds no grant (<c>core.authorization.forbidden</c>), and the user's tenant with another tenant in the address
/// (<c>core.tenant.mismatch</c>). The other tenant goes in the route value <c>TenantResolution:RouteParameter</c> where the route has
/// one, in the query parameter of that name otherwise, which the framework checks alike; an endpoint with
/// <see cref="YAF.Http.Authorization.CrossTenantAttribute"/> is left out of that request. In the other three requests a route with that
/// parameter holds the request's tenant where it is a UUID, the user's own otherwise; without a tenant in the header, such a route is
/// <c>core.tenant.mismatch</c> unless the endpoint is cross-tenant. The suite sends the tenant in the header
/// <c>TenantResolution:Header</c>, and refuses to run for another source. The tables are read before and after, in the scope of the
/// tenants the requests named.
/// <para>
/// Each table is compared as a whole, except <c>yaf_security_events</c> of a context that implements <see cref="ISecurityEventsDbContext"/>,
/// shared across tenants and append-only, where the refusals' own security events, such as <c>authz.denied</c>, are new rows: rows present
/// before must be unchanged and none deleted, compared by id; an added row of the suite's user names no tenant or one of its two; an added row
/// of another actor, from work the suite did not start, names neither. A row names the tenant in <c>tenant_id</c> and each UUID inside
/// <c>data</c> that is a tenant the suite knows: one of its two, one that <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.NewTenant"/>
/// of its factory returned, or the <c>tenant_id</c> of a row read before or after. Any other UUID inside <c>data</c>, such as a message
/// or correlation id, names no tenant. Not known, and so not seen inside <c>data</c>, are a tenant the app creates or seeds without
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.NewTenant"/> and that no row names in <c>tenant_id</c>, and a tenant of
/// another factory, whose database is another. A cross-tenant write, an update or a delete still fails. The store
/// writes every second of the app's clock, which the test clock holds still, so the suite moves
/// <see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.Clock"/> one second and waits until its user's events are stored.
/// </para>
/// <para>
/// Not compared at all is <c>yaf_leases</c> of a context that implements <see cref="ILeasesDbContext"/>: it holds the names of the service's
/// locks and their instants, no tenant's data, and has no row-level security policy, and a singleton worker of the app inserts and renews its
/// lease while the requests run. Every other table of the context, shared across tenants or not, is compared.
/// </para>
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
    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the app of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory whose app the requests are sent to.</param>
    protected CrossTenantRequests(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary>
    /// A request without a tenant is refused with <c>403</c> <c>core.authorization.forbidden</c>, or <c>400</c> <c>core.tenant.mismatch</c>
    /// where its route holds a tenant, which then differs from the request's none.
    /// </summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoTenantIsRefused() => RefusedAsync((_, _) => (null, null), AuthorizationErrors.Forbidden, HttpErrors.TenantMismatch);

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
    // An endpoint whose route holds a tenant, and is not [CrossTenant], answers withRouteTenant where the case gives one.
    private async Task RefusedAsync(
        Func<string, string, (string? Tenant, string? AddressTenant)> choose,
        ErrorDescriptor expected,
        ErrorDescriptor? withRouteTenant = null)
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
        var binders = _factory.Services.GetRequiredService<TemplateBinderFactory>();
        using var client = _factory.CreateClient().As(user);
        foreach (var endpoint in endpoints.Where(endpoint => addressTenant is null || !endpoint.CrossTenant))
        {
            var path = EndpointList.Address(binders, endpoint, settings.RouteParameter, tenant, addressTenant, Text(own));
            using var request = new HttpRequestMessage(new HttpMethod(endpoint.Method), new Uri(path, UriKind.Relative));
            if (tenant is not null)
            {
                request.Headers.Add(settings.Header, tenant);
            }

            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            var code = await CodeAsync(response, ct).ConfigureAwait(false);
            var wanted = endpoint.Route.GetParameter(settings.RouteParameter) is not null && !endpoint.CrossTenant
                ? withRouteTenant ?? expected
                : expected;
            if (code != wanted.Code)
            {
                failures.Add($"{endpoint.Method} {path}: expected {wanted.Code}, got {(int)response.StatusCode} with code '{code}'.");
            }
        }

        await StoredAsync(user, own, other, ct).ConfigureAwait(false);
        var after = await RowsAsync(own, other, ct).ConfigureAwait(false);
        if (after.Tables != before.Tables)
        {
            failures.Add("A row of the app's tables changed.");
        }

        failures.AddRange(SecurityEventRows.Check(
            before.SecurityEvents, after.SecurityEvents, SecurityEventRows.Actor(user), own, other, _factory.IssuedTenants));

        if (failures.Count > 0)
        {
            throw new YafAssertionException(string.Join('\n', failures));
        }
    }

    // Moves the app's clock one second, so that the store writes what is queued, and waits until each security event of the user is stored.
    private async Task StoredAsync(UserId user, TenantId own, TenantId other, CancellationToken ct)
    {
        if (!typeof(ISecurityEventsDbContext).IsAssignableFrom(typeof(TDbContext)))
        {
            return;
        }

        var (actor, recorded) = (SecurityEventRows.Actor(user), _factory.SecurityEvents.Count(e => e.Actor?.UserId == user));
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        await Eventually.Async(
                async () =>
                {
                    var stored = (await RowsAsync(own, other, ct).ConfigureAwait(false)).SecurityEvents.Count(row => row.Actor == actor);
                    if (stored < recorded)
                    {
                        throw new YafAssertionException($"{stored} of the user's {recorded} security events are stored.");
                    }
                },
                TimeSpan.FromSeconds(10),
                ct)
            .ConfigureAwait(false);
    }

    private static PermissionGrant Grant(EndpointList.Entry endpoint)
    {
        var permission = endpoint.Permission;
        return new PermissionGrant(permission.Feature, permission.Permission);
    }

    private static string Text(TenantId tenant) => tenant.Value.ToString("D", CultureInfo.InvariantCulture);

    // One fingerprint per table of the context, read in the scope of both tenants: a request names one of them, or none and can write in none.
    // The security events table is read row by row instead, empty for a context without one. The leases table is not read: no tenant's data.
    private async Task<(string Tables, IReadOnlyList<SecurityEventRow> SecurityEvents)> RowsAsync(
        TenantId own, TenantId other, CancellationToken ct)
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
                foreach (var table in db.Model.GetEntityTypes()
                    .Where(type => type.GetTableName() is not null && type.ClrType != typeof(SecurityEventRow) && type.ClrType != typeof(LeaseRow))
                    .Select(type => sql.DelimitIdentifier(type.GetTableName()!, type.GetSchema())).Distinct())
                {
                    var query = "SELECT md5(coalesce(string_agg(t::text, ',' ORDER BY t::text), '')) AS \"Value\" FROM " + table + " AS t";
                    var fingerprint = await db.Database.SqlQueryRaw<string>(query).SingleAsync(ct).ConfigureAwait(false);
                    rows.Append(table).Append('=').Append(fingerprint).Append('\n');
                }

                var securityEvents = db is ISecurityEventsDbContext events
                    ? await SecurityEventRows.ReadAsync(events, ct).ConfigureAwait(false)
                    : [];
                return (rows.ToString(), securityEvents);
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

/// <summary>
/// The comparison of <c>yaf_security_events</c> for <see cref="CrossTenantRequests{TEntryPoint, TDbContext}"/> (plan 0023, T68): the table
/// may only be appended to, and the rows added may name only the suite's tenants.
/// </summary>
internal static partial class SecurityEventRows
{
    // The actor a security event of the user's request carries, written <kind>:<id> as the store writes it.
    public static string Actor(UserId user) => "user:" + user.Value.ToString("D", CultureInfo.InvariantCulture);

    public static async Task<IReadOnlyList<SecurityEventRow>> ReadAsync(ISecurityEventsDbContext db, CancellationToken ct) =>
        await db.SecurityEvents.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

    // What breaks the rule: a row present before that changed or is gone, compared by id; a row the suite's user added that names a
    // tenant other than its two; a row another actor added that names one of them. issued are the tenants the factory handed out.
    public static IReadOnlyList<string> Check(
        IReadOnlyList<SecurityEventRow> before,
        IReadOnlyList<SecurityEventRow> after,
        string actor,
        TenantId own,
        TenantId other,
        IEnumerable<TenantId> issued)
    {
        List<string> failures = [];
        var known = before.Concat(after).Where(row => row.Tenant is not null).Select(row => row.Tenant!.Value)
            .Concat(issued.Select(tenant => tenant.Value)).Append(own.Value).Append(other.Value).ToHashSet();
        var earlier = before.Select(row => row.Id).ToHashSet();
        var earlierPrints = before.Select(Fingerprint).ToHashSet(StringComparer.Ordinal);
        var laterPrints = after.Select(Fingerprint).ToHashSet(StringComparer.Ordinal);
        foreach (var row in before.Where(row => !laterPrints.Contains(Fingerprint(row))))
        {
            failures.Add(after.Any(later => later.Id == row.Id) ? $"Security event {row.Id} changed." : $"Security event {row.Id} was deleted.");
        }

        foreach (var row in after.Where(row => earlier.Contains(row.Id) && !earlierPrints.Contains(Fingerprint(row))))
        {
            failures.Add($"Security event {row.Id} changed.");
        }

        foreach (var row in after.Where(row => !earlier.Contains(row.Id)))
        {
            foreach (var tenant in Tenants(row, known))
            {
                var suites = tenant == own.Value || tenant == other.Value;
                if (row.Actor == actor && !suites)
                {
                    failures.Add($"Security event {row.Id} of the suite's user names tenant {tenant}, which is not one of the suite's.");
                }
                else if (row.Actor != actor && suites)
                {
                    failures.Add($"Security event {row.Id} of another actor names tenant {tenant}, one of the suite's.");
                }
            }
        }

        return [.. failures.Distinct(StringComparer.Ordinal)];
    }

    // The tenants a row names: tenant_id, and each UUID inside data that is a known tenant (#1302, #1354 F1), whatever its key.
    private static IEnumerable<Guid> Tenants(SecurityEventRow row, HashSet<Guid> known)
    {
        var inData = row.Data is null
            ? []
            : Uuid().Matches(row.Data).Select(match => Guid.Parse(match.Value, CultureInfo.InvariantCulture)).Where(known.Contains);
        return (row.Tenant is { } tenant ? inData.Prepend(tenant) : inData).Distinct();
    }

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex Uuid();

    // Every value of the row, so that a change to any column changes it.
    private static string Fingerprint(SecurityEventRow row) => JsonSerializer.Serialize(row);
}
