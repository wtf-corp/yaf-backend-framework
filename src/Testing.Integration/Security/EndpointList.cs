using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.Extensions.DependencyInjection;
using YAF.Http.Authorization;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// The tenant-scoped endpoints of a running app: every route endpoint that needs a permission, which is checked in the request's tenant.
/// That is an endpoint whose request is <c>[RequiresPermission]</c>, from which the mapping derives <see cref="RequirePermissionAttribute"/>,
/// and one that declares the attribute by hand. One entry per HTTP method, <c>GET</c> for an endpoint that names none.
/// </summary>
internal static class EndpointList
{
    private const string RouteValue = "00000000-0000-7000-8000-000000000001";

    /// <summary>Lists the tenant-scoped endpoints of the app whose services are <paramref name="services"/>.</summary>
    /// <param name="services">The root services of the started app.</param>
    /// <returns>The endpoints, in the order the app maps them.</returns>
    public static IReadOnlyList<Entry> TenantScoped(IServiceProvider services) =>
    [
        .. services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<RequirePermissionAttribute>() is not null)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(method => new Entry(
                    method,
                    endpoint.RoutePattern,
                    endpoint.Metadata.GetMetadata<RequirePermissionAttribute>()!,
                    endpoint.Metadata.GetMetadata<CrossTenantAttribute>() is not null))),
    ];

    /// <summary>
    /// Makes the path and query of a request to <paramref name="endpoint"/>, with a fixed id in each of its other parameters. The tenant
    /// parameter gets <paramref name="addressTenant"/>, in the route where it has one and in the query otherwise; without one, a route with
    /// the parameter gets <paramref name="tenant"/> where that is a UUID and <paramref name="ownTenant"/> otherwise.
    /// </summary>
    /// <param name="binders">The app's template binders.</param>
    /// <param name="endpoint">The endpoint.</param>
    /// <param name="tenantParameter">The name of the route value and query parameter that hold a tenant.</param>
    /// <param name="tenant">The tenant the request names in its header, or <see langword="null"/>.</param>
    /// <param name="addressTenant">The other tenant for the address, or <see langword="null"/>.</param>
    /// <param name="ownTenant">The tenant in which the user holds grants.</param>
    /// <returns>The path and query.</returns>
    public static string Address(TemplateBinderFactory binders, Entry endpoint, string tenantParameter, string? tenant, string? addressTenant, string ownTenant)
    {
        var values = new RouteValueDictionary();
        foreach (var parameter in endpoint.Route.Parameters.Where(parameter => parameter.Name != tenantParameter))
        {
            values[parameter.Name] = parameter.ParameterPolicies.Any(policy => policy.Content is "int" or "long") ? "1" : RouteValue;
        }

        // A route with a tenant always needs one: the other tenant when the case names it, otherwise the header's tenant where that is an id,
        // so that only the case's own fault is in the request, and the user's tenant for a missing or malformed one.
        if (addressTenant is not null)
        {
            values[tenantParameter] = addressTenant;
        }
        else if (endpoint.Route.GetParameter(tenantParameter) is not null)
        {
            values[tenantParameter] = Guid.TryParse(tenant, out _) ? tenant : ownTenant;
        }

        return binders.Create(endpoint.Route).BindValues(values)
            ?? throw new InvalidOperationException($"No address could be made for the route '{endpoint.Route.RawText}'.");
    }

    /// <summary>A tenant-scoped endpoint for one HTTP method.</summary>
    /// <param name="Method">The HTTP method.</param>
    /// <param name="Route">The route pattern.</param>
    /// <param name="Permission">The permission the endpoint needs.</param>
    /// <param name="CrossTenant">Whether the endpoint carries <see cref="CrossTenantAttribute"/>, so that a tenant in its address may differ.</param>
    public sealed record Entry(string Method, RoutePattern Route, RequirePermissionAttribute Permission, bool CrossTenant);
}
