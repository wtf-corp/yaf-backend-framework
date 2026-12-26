using YAF.Application.Authorization;
using YAF.Application.Errors;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The second step of the default pipeline: turns the known infrastructure exceptions into failures, lets cancellation pass, and rethrows
/// any other exception without logging it.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// <see cref="ConcurrencyConflictException"/> becomes <see cref="ApplicationErrors.ConcurrencyConflict"/> and
/// <see cref="DependencyUnavailableException"/> becomes <see cref="ApplicationErrors.DependencyUnavailable"/>,
/// <see cref="InvalidCursorException"/> becomes <see cref="ApplicationErrors.InvalidCursor"/>, and
/// <see cref="ElevationDeniedException"/> becomes <see cref="AuthorizationErrors.Forbidden"/>.
/// <see cref="OperationCanceledException"/> and any other exception are rethrown unchanged and not logged: the entry point that finally
/// handles the exception logs it, once (over HTTP, <c>YafExceptionHandler</c>).
/// </remarks>
public sealed class ExceptionBoundaryMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    /// <summary>Runs the rest of the pipeline and turns the known infrastructure exceptions into failures.</summary>
    /// <param name="request">The request; the middleware does not read it.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The result of <paramref name="next"/>, or a failure with the error of a known infrastructure exception.</returns>
    public async ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            return await next(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ConcurrencyConflictException)
        {
            return ResultFactory.Failure<TResult>([ApplicationErrors.ConcurrencyConflict.ToError()]);
        }
        catch (DependencyUnavailableException)
        {
            return ResultFactory.Failure<TResult>([ApplicationErrors.DependencyUnavailable.ToError()]);
        }
        catch (InvalidCursorException)
        {
            return ResultFactory.Failure<TResult>([ApplicationErrors.InvalidCursor.ToError()]);
        }
        catch (ElevationDeniedException)
        {
            return ResultFactory.Failure<TResult>([AuthorizationErrors.Forbidden.ToError()]);
        }
    }
}
