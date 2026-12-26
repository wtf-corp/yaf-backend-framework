using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace YAF.Http.MinimalApis;

/// <summary>
/// Turns the <see cref="Result"/> or <see cref="Result{T}"/> of a use case into a typed result of a minimal API endpoint. Each method
/// answers through the matching method of <see cref="HttpResultMapper"/>, so a result gives the same response whichever style serves it.
/// The typed result tells the API documentation of the success and the problem document; the <c>304 Not Modified</c> of
/// <see cref="ToHttpResult{T}(Result{T}, HttpContext)"/> adds no response metadata.
/// </summary>
/// <remarks>
/// A failure, including a <see langword="default"/> result, is the problem document that the <see cref="IProblemDetailsMapper"/> of the
/// request's services maps (registered by
/// <see cref="YafHttpExtensions.AddYafHttp(Microsoft.Extensions.Hosting.IHostApplicationBuilder)"/>), with its status. A failure that
/// carries <see cref="AuthorizationErrors.StepUpRequired"/> also carries
/// <c>WWW-Authenticate: Bearer error="insufficient_user_authentication"</c>. A value that is an <see cref="IVersionedResponse"/>, read
/// with <c>GET</c> or <c>HEAD</c>, carries its version as a strong <c>ETag</c>, and a matching <c>If-None-Match</c> is answered with
/// <c>304</c>. The response is decided when the typed result is created, so every method takes the request being answered.
/// </remarks>
/// <example>
/// <code language="csharp">
/// /// &lt;summary&gt;Gets one session.&lt;/summary&gt;
/// private static async Task&lt;Results&lt;Ok&lt;SessionResponse&gt;, StatusCodeHttpResult, ProblemHttpResult&gt;&gt; Handle(
///     SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
///     =&gt; (await dispatcher.SendAsync(new GetSessionQuery(id), ct)).ToHttpResult(httpContext);
/// </code>
/// </example>
public static class ResultHttpExtensions
{
    /// <summary>Answers a result without a value: <c>204 No Content</c> on success, a problem document on failure.</summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(new PublishSessionCommand(id), ct)).ToHttpResult(httpContext);
    /// </code>
    /// </example>
    /// <param name="result">The result of the use case.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>The typed result to return from the endpoint.</returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<NoContent, ProblemHttpResult> ToHttpResult(this Result result, HttpContext httpContext) =>
        HttpResultMapper.ToResponse(result, httpContext) switch
        {
            NoContent noContent => noContent,
            ProblemHttpResult problem => problem,
            var other => throw Unexpected(other),
        };

    /// <summary>
    /// Answers a result with a value: <c>200 OK</c> with the value as the body on success, a problem document on failure. A versioned
    /// value read with <c>GET</c> or <c>HEAD</c> carries its <c>ETag</c> and answers a matching <c>If-None-Match</c> with <c>304</c>.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(new GetSessionQuery(id), ct)).ToHttpResult(httpContext);
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="result">The result of the use case.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>
    /// The typed result to return from the endpoint: <see cref="Ok{TValue}"/>, a <see cref="StatusCodeHttpResult"/> of <c>304</c> with the
    /// <c>ETag</c> and no body, or the problem document.
    /// </returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<Ok<T>, StatusCodeHttpResult, ProblemHttpResult> ToHttpResult<T>(this Result<T> result, HttpContext httpContext) =>
        HttpResultMapper.ToResponse(result, httpContext) switch
        {
            Ok<T> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            ProblemHttpResult problem => problem,
            var other => throw Unexpected(other),
        };

    /// <summary>
    /// Answers the creation of a resource: <c>201 Created</c> with a <c>Location</c> header and the value as the body on success, a
    /// problem document on failure.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(command, ct))
    ///     .ToCreatedHttpResult(session =&gt; new Uri($"/api/v1/sessions/{session.Id}", UriKind.Relative), httpContext);
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="result">The result of the use case.</param>
    /// <param name="location">Gives the URI of the created resource from the value; called only on success.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>The typed result to return from the endpoint.</returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<Created<T>, ProblemHttpResult> ToCreatedHttpResult<T>(
        this Result<T> result, Func<T, Uri> location, HttpContext httpContext) =>
        HttpResultMapper.ToCreatedResponse(result, location, httpContext) switch
        {
            Created<T> created => created,
            ProblemHttpResult problem => problem,
            var other => throw Unexpected(other),
        };

    /// <summary>
    /// Answers work accepted to run later: <c>202 Accepted</c> with a <c>Location</c> header and the value as the body on success, a
    /// problem document on failure.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(command, ct))
    ///     .ToAcceptedHttpResult(export =&gt; new Uri($"/api/v1/exports/{export.Id}", UriKind.Relative), httpContext);
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="result">The result of the use case.</param>
    /// <param name="location">Gives the URI where the caller follows the work, from the value; called only on success.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>The typed result to return from the endpoint.</returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<Accepted<T>, ProblemHttpResult> ToAcceptedHttpResult<T>(
        this Result<T> result, Func<T, Uri> location, HttpContext httpContext) =>
        HttpResultMapper.ToAcceptedResponse(result, location, httpContext) switch
        {
            Accepted<T> accepted => accepted,
            ProblemHttpResult problem => problem,
            var other => throw Unexpected(other),
        };

    /// <summary>
    /// Answers a result without a value: <c>204 No Content</c> on success, a problem document on failure. The same response as
    /// <see cref="ToHttpResult(Result, HttpContext)"/>, under a name that says so at the call.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(new DeleteSessionCommand(id), ct)).ToNoContentHttpResult(httpContext);
    /// </code>
    /// </example>
    /// <param name="result">The result of the use case.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>The typed result to return from the endpoint.</returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<NoContent, ProblemHttpResult> ToNoContentHttpResult(this Result result, HttpContext httpContext) =>
        result.ToHttpResult(httpContext);

    // HttpResultMapper answers with the typed results above only; anything else is a change there that this helper must follow.
    private static UnreachableException Unexpected(HttpResult response) =>
        new($"HttpResultMapper answered with {response.GetType().Name}, which the typed result cannot hold.");
}
