using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using YAF.Core.Results;

namespace YAF.Http.MinimalApis;

/// <summary>
/// Turns the <see cref="Result"/> or <see cref="Result{T}"/> of a use case into a typed result of a minimal API endpoint, so that the API
/// documentation knows both responses an endpoint can give. They answer as <see cref="HttpResultMapper"/> does.
/// </summary>
/// <remarks>
/// A failure, including a <see langword="default"/> result, is the problem document that the <see cref="IProblemDetailsMapper"/> of the
/// request's services maps (registered by
/// <see cref="YafHttpExtensions.AddYafHttp(Microsoft.Extensions.Hosting.IHostApplicationBuilder)"/>), with its status. The document is
/// built when the typed result is created, so every method takes the request being answered.
/// </remarks>
/// <example>
/// <code language="csharp">
/// /// &lt;summary&gt;Gets one session.&lt;/summary&gt;
/// private static async Task&lt;Results&lt;Ok&lt;SessionResponse&gt;, ProblemHttpResult&gt;&gt; Handle(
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
    public static Results<NoContent, ProblemHttpResult> ToHttpResult(this Result result, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        return result.IsSuccess ? TypedResults.NoContent() : Problem(result.Errors, httpContext);
    }

    /// <summary>Answers a result with a value: <c>200 OK</c> with the value as the body on success, a problem document on failure.</summary>
    /// <example>
    /// <code language="csharp">
    /// return (await dispatcher.SendAsync(new GetSessionQuery(id), ct)).ToHttpResult(httpContext);
    /// </code>
    /// </example>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="result">The result of the use case.</param>
    /// <param name="httpContext">The request being answered; its services must hold the <see cref="IProblemDetailsMapper"/>.</param>
    /// <returns>The typed result to return from the endpoint.</returns>
    /// <exception cref="InvalidOperationException">The result is a failure and no <see cref="IProblemDetailsMapper"/> is registered.</exception>
    public static Results<Ok<T>, ProblemHttpResult> ToHttpResult<T>(this Result<T> result, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : Problem(result.Errors, httpContext);
    }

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
        this Result<T> result, Func<T, Uri> location, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(httpContext);
        return result.IsSuccess ? TypedResults.Created(location(result.Value), result.Value) : Problem(result.Errors, httpContext);
    }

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
        this Result<T> result, Func<T, Uri> location, HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(httpContext);
        return result.IsSuccess ? TypedResults.Accepted(location(result.Value), result.Value) : Problem(result.Errors, httpContext);
    }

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

    private static ProblemHttpResult Problem(IReadOnlyList<Error> errors, HttpContext httpContext) =>
        TypedResults.Problem(httpContext.RequestServices.GetRequiredService<IProblemDetailsMapper>().Map(errors, httpContext));
}
