using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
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

    /// <summary>A tenant-scoped endpoint for one HTTP method.</summary>
    /// <param name="Method">The HTTP method.</param>
    /// <param name="Route">The route pattern.</param>
    /// <param name="Permission">The permission the endpoint needs.</param>
    /// <param name="CrossTenant">Whether the endpoint carries <see cref="CrossTenantAttribute"/>, so that a tenant in its address may differ.</param>
    public sealed record Entry(string Method, RoutePattern Route, RequirePermissionAttribute Permission, bool CrossTenant);
}
