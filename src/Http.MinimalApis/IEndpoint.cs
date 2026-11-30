using Microsoft.AspNetCore.Routing;

namespace YAF.Http.MinimalApis;

/// <summary>
/// A minimal API endpoint: a class that adds its route in <see cref="Map"/>. The endpoint registry generator finds every class of the
/// assembly that implements this interface, and <see cref="EndpointRouteBuilderExtensions.MapEndpoints{TMarker}"/> maps them.
/// </summary>
/// <remarks>
/// The endpoint holds no logic: it binds, builds the request, sends it through the dispatcher and maps the result. Its handler is a named
/// method with XML docs, not a lambda, so that the API documentation carries them.
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed class GetSessionEndpoint : IEndpoint
/// {
///     public static void Map(IEndpointRouteBuilder routes) => routes.MapGet("/api/v1/sessions/{id}", Handle);
///
///     /// &lt;summary&gt;Gets one session.&lt;/summary&gt;
///     private static async Task&lt;IResult&gt; Handle(SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
///         => HttpResultMapper.ToResponse(await dispatcher.SendAsync(new GetSessionQuery(id), ct), httpContext);
/// }
/// </code>
/// </example>
public interface IEndpoint
{
    /// <summary>Adds the endpoint's route, handler and metadata to <paramref name="routes"/>.</summary>
    /// <param name="routes">The application or the route group the endpoint is added to.</param>
    static abstract void Map(IEndpointRouteBuilder routes);
}
