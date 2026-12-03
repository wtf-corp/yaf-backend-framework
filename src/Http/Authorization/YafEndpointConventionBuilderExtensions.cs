using Microsoft.AspNetCore.Builder;

namespace YAF.Http.Authorization;

/// <summary>Declares the authorization of an endpoint on its route builder (<c>08</c> §2, §3).</summary>
public static class YafEndpointConventionBuilderExtensions
{
    /// <summary>
    /// Adds <see cref="RequirePermissionAttribute"/> to the endpoint, as writing the attribute on its handler does: the caller must hold
    /// the permission in the request's tenant. Use it only on an endpoint that dispatches no request.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// app.MapGet("/sessions/export", ExportAsync).RequirePermission("sessions", "export");
    /// </code>
    /// </example>
    /// <typeparam name="TBuilder">The type of the route builder.</typeparam>
    /// <param name="builder">The route builder of the endpoint.</param>
    /// <param name="feature">The name of the feature, as the capability catalogue declares it.</param>
    /// <param name="permission">The name of the permission within the feature.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="feature"/> or <paramref name="permission"/> is empty or white space.</exception>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string feature, string permission)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new RequirePermissionAttribute(feature, permission));
    }

    /// <summary>
    /// Adds <see cref="CrossTenantAttribute"/> to the endpoint: its route or query may name a tenant other than the request's. It grants
    /// nothing.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// app.MapGet("/tenants/{tenantId}/sessions/count", CountAsync).RequirePermission("sessions", "view").CrossTenant();
    /// </code>
    /// </example>
    /// <typeparam name="TBuilder">The type of the route builder.</typeparam>
    /// <param name="builder">The route builder of the endpoint.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static TBuilder CrossTenant<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new CrossTenantAttribute());
    }
}
