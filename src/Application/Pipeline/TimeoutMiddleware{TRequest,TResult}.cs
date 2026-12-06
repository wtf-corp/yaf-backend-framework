using System.Reflection;
using Microsoft.Extensions.Options;
using YAF.Application.Errors;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The timeout step of the pipeline: runs the rest of the pipeline with a cancellation linked to the caller's that also fires after the
/// request's <see cref="TimeoutAttribute"/> seconds, or after <see cref="PipelineOptions.DefaultTimeout"/> for a request without one.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// When the limit, not the caller, cancels the request, it fails with <see cref="ApplicationErrors.RequestTimeout"/>. The caller's own
/// cancellation passes unchanged. A request without the marker runs without a limit while no default is set. The limit is measured with the
/// registered <see cref="TimeProvider"/>.
/// </remarks>
public sealed class TimeoutMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    private static readonly TimeSpan? s_marked = typeof(TRequest).GetCustomAttribute<TimeoutAttribute>(inherit: false) is { } marker
        ? TimeSpan.FromSeconds(marker.Seconds)
        : null;

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan? _limit;

    /// <summary>Creates the middleware; the dispatcher creates it per request from the scope.</summary>
    /// <param name="timeProvider">The clock that measures the limit.</param>
    /// <param name="options">The pipeline's settings, for the default limit.</param>
    public TimeoutMiddleware(TimeProvider timeProvider, IOptions<PipelineOptions> options)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        _timeProvider = timeProvider;
        _limit = s_marked ?? options.Value.DefaultTimeout;
    }

    /// <summary>Runs the rest of the pipeline within the request's limit.</summary>
    /// <param name="request">The request; the middleware reads only its type's marker.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The result of <paramref name="next"/>, or a failure with <see cref="ApplicationErrors.RequestTimeout"/> when the limit cancelled it.</returns>
    public async ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (_limit is not { } limit)
        {
            return await next(ct).ConfigureAwait(false);
        }

        using var timeout = new CancellationTokenSource(limit, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            return await next(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return ResultFactory.Failure<TResult>([ApplicationErrors.RequestTimeout.ToError()]);
        }
    }
}
