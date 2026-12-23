using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Core.Results;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace YAF.Http.Controllers;

/// <summary>
/// The base of a YAF API controller: an action builds a request, sends it through <see cref="IDispatcher"/> with a <c>Send</c> method and
/// returns the response <see cref="HttpResultMapper"/> gives for the result, which is the response of a minimal API endpoint. A failure is
/// the problem document of the <see cref="IProblemDetailsMapper"/> that <c>AddYafHttp</c> registers.
/// </summary>
/// <example>
/// <code language="csharp">
/// [Route("api/v1/sessions")]
/// public sealed class SessionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
/// {
///     [HttpPost]
///     public Task&lt;IActionResult&gt; Create(CreateSessionCommand command, CancellationToken ct) =>
///         SendCreated(command, "GetSession", session => new { sessionId = session.Id }, ct);
///
///     [HttpGet("{sessionId}", Name = "GetSession")]
///     public Task&lt;IActionResult&gt; Get(SessionId sessionId, CancellationToken ct) => Send(new GetSessionQuery(sessionId), ct);
/// }
/// </code>
/// </example>
[ApiController]
public abstract class YafControllerBase : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    /// <summary>Creates the controller with the dispatcher its actions send requests through.</summary>
    /// <param name="dispatcher">The dispatcher of the request's scope.</param>
    protected YafControllerBase(IDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
    }

    /// <summary>Sends a request with a value: <c>200 OK</c> with the value as the body on success, a problem document on failure.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="request">The request to send.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The response to execute.</returns>
    protected Task<IActionResult> Send<T>(IRequest<Result<T>> request, CancellationToken ct) =>
        RespondAsync(request, result => HttpResultMapper.ToResponse(result, HttpContext), ct);

    /// <summary>Sends a request without a value: <c>204 No Content</c> on success, a problem document on failure.</summary>
    /// <param name="request">The request to send.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The response to execute.</returns>
    protected Task<IActionResult> Send(IRequest<Result> request, CancellationToken ct) =>
        RespondAsync(request, result => HttpResultMapper.ToResponse(result, HttpContext), ct);

    /// <summary>
    /// Sends a request that creates a resource: <c>201 Created</c> with the value as the body and a <c>Location</c> header with the path
    /// of the route named <paramref name="routeName"/>, a problem document on failure.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="request">The request to send.</param>
    /// <param name="routeName">The name of the route that reads the created resource.</param>
    /// <param name="routeValues">Gives the route's values from the value; called only on success.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The response to execute.</returns>
    /// <exception cref="InvalidOperationException">On success, no route named <paramref name="routeName"/> takes the values.</exception>
    protected Task<IActionResult> SendCreated<T>(IRequest<Result<T>> request, string routeName, Func<T, object?> routeValues, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(routeValues);
        return RespondAsync(request, result => HttpResultMapper.ToCreatedResponse(result, value => Location(routeName, routeValues(value)), HttpContext), ct);
    }

    /// <summary>
    /// Sends a request whose work runs later: <c>202 Accepted</c> with the value as the body and a <c>Location</c> header with the path
    /// of the route named <paramref name="routeName"/>, where the caller follows the work, a problem document on failure.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="request">The request to send.</param>
    /// <param name="routeName">The name of the route where the caller follows the work.</param>
    /// <param name="routeValues">Gives the route's values from the value; called only on success.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The response to execute.</returns>
    /// <exception cref="InvalidOperationException">On success, no route named <paramref name="routeName"/> takes the values.</exception>
    protected Task<IActionResult> SendAccepted<T>(IRequest<Result<T>> request, string routeName, Func<T, object?> routeValues, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(routeValues);
        return RespondAsync(request, result => HttpResultMapper.ToAcceptedResponse(result, value => Location(routeName, routeValues(value)), HttpContext), ct);
    }

    /// <inheritdoc cref="Send(IRequest{Result}, CancellationToken)"/>
    protected Task<IActionResult> SendNoContent(IRequest<Result> request, CancellationToken ct) => Send(request, ct);

    private async Task<IActionResult> RespondAsync<TResult>(IRequest<TResult> request, Func<TResult, HttpResult> map, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new HttpResultActionResult(map(await _dispatcher.SendAsync(request, ct).ConfigureAwait(false)));
    }

    // A path, as the minimal API helpers are given, not an absolute URI.
    private Uri Location(string routeName, object? routeValues) =>
        new(HttpContext.RequestServices.GetRequiredService<LinkGenerator>().GetPathByName(HttpContext, routeName, routeValues)
            ?? throw new InvalidOperationException($"No route named '{routeName}' takes the given values."), UriKind.Relative);
}
