using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using YAF.Application.Authorization;
using YAF.Http.Authorization;

namespace YAF.Http.MinimalApis;

/// <summary>
/// Maps minimal API routes by the request they dispatch, so that the endpoint's authorization comes from the request type's marker
/// (<c>08</c> §2).
/// </summary>
public static class YafRouteBuilderExtensions
{
    // The default authorization of a group: an authenticated caller, and then only an endpoint that declares its own access. The
    // fallback policy of UseYafHttp applies to an endpoint with no authorization metadata at all; on a group this policy is always part
    // of the endpoint's, so it lets through every endpoint that declares something besides it.
    private static readonly AuthorizationPolicy s_groupDefault = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(static context => context.Resource is HttpContext http && DeclaresAccess(http.GetEndpoint()))
        .Build();

    /// <summary>
    /// Maps a <c>GET</c> route whose handler sends <typeparamref name="TRequest"/>, and derives the endpoint's edge check from the
    /// request type's marker as <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> does.
    /// </summary>
    /// <remarks>Map it before the host starts. The application pipeline still checks the request when it is sent.</remarks>
    /// <example>
    /// <code language="csharp">
    /// sessions.MapYafGet&lt;GetSessionQuery&gt;("/{sessionId}", GetAsync);
    /// </code>
    /// </example>
    /// <typeparam name="TRequest">The type of the request the handler sends.</typeparam>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">The handler: it binds the input, builds the request and sends it.</param>
    /// <returns>The route builder of the endpoint, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TRequest"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker.
    /// </exception>
    public static RouteHandlerBuilder MapYafGet<TRequest>(this IEndpointRouteBuilder routes, string pattern, Delegate handler) =>
        routes.MapGet(pattern, handler).Dispatches<TRequest>();

    /// <summary>
    /// Maps a <c>POST</c> route whose handler sends <typeparamref name="TRequest"/>, and derives the endpoint's edge check from the
    /// request type's marker as <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> does.
    /// </summary>
    /// <remarks>Map it before the host starts. The application pipeline still checks the request when it is sent.</remarks>
    /// <example>
    /// <code language="csharp">
    /// sessions.MapYafPost&lt;CreateSessionCommand&gt;("/", CreateAsync);
    /// </code>
    /// </example>
    /// <typeparam name="TRequest">The type of the request the handler sends.</typeparam>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">The handler: it binds the input, builds the request and sends it.</param>
    /// <returns>The route builder of the endpoint, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TRequest"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker.
    /// </exception>
    public static RouteHandlerBuilder MapYafPost<TRequest>(this IEndpointRouteBuilder routes, string pattern, Delegate handler) =>
        routes.MapPost(pattern, handler).Dispatches<TRequest>();

    /// <summary>
    /// Maps a <c>PUT</c> route whose handler sends <typeparamref name="TRequest"/>, and derives the endpoint's edge check from the
    /// request type's marker as <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> does.
    /// </summary>
    /// <remarks>Map it before the host starts. The application pipeline still checks the request when it is sent.</remarks>
    /// <example>
    /// <code language="csharp">
    /// sessions.MapYafPut&lt;ReplaceSessionCommand&gt;("/{sessionId}", ReplaceAsync);
    /// </code>
    /// </example>
    /// <typeparam name="TRequest">The type of the request the handler sends.</typeparam>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">The handler: it binds the input, builds the request and sends it.</param>
    /// <returns>The route builder of the endpoint, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TRequest"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker.
    /// </exception>
    public static RouteHandlerBuilder MapYafPut<TRequest>(this IEndpointRouteBuilder routes, string pattern, Delegate handler) =>
        routes.MapPut(pattern, handler).Dispatches<TRequest>();

    /// <summary>
    /// Maps a <c>PATCH</c> route whose handler sends <typeparamref name="TRequest"/>, and derives the endpoint's edge check from the
    /// request type's marker as <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> does.
    /// </summary>
    /// <remarks>Map it before the host starts. The application pipeline still checks the request when it is sent.</remarks>
    /// <example>
    /// <code language="csharp">
    /// sessions.MapYafPatch&lt;RenameSessionCommand&gt;("/{sessionId}/title", RenameAsync);
    /// </code>
    /// </example>
    /// <typeparam name="TRequest">The type of the request the handler sends.</typeparam>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">The handler: it binds the input, builds the request and sends it.</param>
    /// <returns>The route builder of the endpoint, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TRequest"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker.
    /// </exception>
    public static RouteHandlerBuilder MapYafPatch<TRequest>(this IEndpointRouteBuilder routes, string pattern, Delegate handler) =>
        routes.MapPatch(pattern, handler).Dispatches<TRequest>();

    /// <summary>
    /// Maps a <c>DELETE</c> route whose handler sends <typeparamref name="TRequest"/>, and derives the endpoint's edge check from the
    /// request type's marker as <see cref="YafEndpointConventionBuilderExtensions.Dispatches{TRequest}(RouteHandlerBuilder)"/> does.
    /// </summary>
    /// <remarks>Map it before the host starts. The application pipeline still checks the request when it is sent.</remarks>
    /// <example>
    /// <code language="csharp">
    /// sessions.MapYafDelete&lt;DeleteSessionCommand&gt;("/{sessionId}", DeleteAsync);
    /// </code>
    /// </example>
    /// <typeparam name="TRequest">The type of the request the handler sends.</typeparam>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">The handler: it binds the input, builds the request and sends it.</param>
    /// <returns>The route builder of the endpoint, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TRequest"/> is <see cref="SystemOnlyAttribute"/>, or does not carry exactly one authorization marker.
    /// </exception>
    public static RouteHandlerBuilder MapYafDelete<TRequest>(this IEndpointRouteBuilder routes, string pattern, Delegate handler) =>
        routes.MapDelete(pattern, handler).Dispatches<TRequest>();

    /// <summary>
    /// Maps a route group under <paramref name="prefix"/> that denies by default and is tagged with the prefix's last segment. An endpoint
    /// of the group needs an authenticated caller and is then refused, unless it declares its own access: through the request it
    /// dispatches (<c>MapYaf*&lt;TRequest&gt;</c>, <c>.Dispatches&lt;TRequest&gt;()</c>), with a hand-written
    /// <see cref="RequirePermissionAttribute"/>, or with ASP.NET Core's own authorization metadata.
    /// </summary>
    /// <remarks>The version set of the group comes in a later release.</remarks>
    /// <example>
    /// <code language="csharp">
    /// var sessions = app.MapYafGroup("/sessions");
    /// sessions.MapYafPost&lt;CreateSessionCommand&gt;("/", CreateAsync);
    /// </code>
    /// </example>
    /// <param name="routes">The application or the route group the group is added to.</param>
    /// <param name="prefix">The route prefix of the group; its last segment becomes the group's tag.</param>
    /// <returns>The builder of the group, to map its endpoints on.</returns>
    public static RouteGroupBuilder MapYafGroup(this IEndpointRouteBuilder routes, string prefix)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(prefix);
        var group = routes.MapGroup(prefix).WithMetadata(s_groupDefault);
        var trimmed = prefix.TrimEnd('/');
        var tag = trimmed[(trimmed.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
        return tag.Length == 0 ? group : group.WithTags(tag);
    }

    private static bool DeclaresAccess(Endpoint? endpoint) =>
        endpoint is not null
        && (endpoint.Metadata.GetMetadata<IAuthorizationRequirementData>() is not null
            || endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
            || endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>().Any(static policy => !ReferenceEquals(policy, s_groupDefault)));
}
