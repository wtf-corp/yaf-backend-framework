using System.Reflection;
using Microsoft.Extensions.Options;
using YAF.Application.Errors;
using YAF.Application.Input;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The reduced, fixed pipeline of an entry point that is not a request (a consumed message or a job): exception boundary, timeout, the input
/// guard on the payload's strings, then the unit of work (<c>04</c> §6).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ConcurrencyConflictException"/> becomes <see cref="ApplicationErrors.ConcurrencyConflict"/> and
/// <see cref="DependencyUnavailableException"/> becomes <see cref="ApplicationErrors.DependencyUnavailable"/>; cancellation and any other
/// exception are rethrown without logging, since the runtime that retries, parks or dead-letters the work logs it (<c>04</c> §3, amendment
/// of 2026-11-28).
/// </para>
/// <para>
/// The limit is the one the caller passes, such as a job row's, else the <see cref="TimeoutAttribute"/> on the handler type, else
/// <see cref="PipelineOptions.DefaultTimeout"/>; when it, not the
/// caller, cancels the work, the work fails with <see cref="ApplicationErrors.RequestTimeout"/>. A payload with a string the input guard
/// refuses fails with one <see cref="InputErrors.InvalidCharacters"/> per string and the work does not run; the payload is never changed.
/// <see cref="RunGuardedAsync"/> also tells the caller whether the guard refused the payload, since the work may return the same code.
/// </para>
/// <para>
/// There is no authorization step: the entry point runs as the system principal, and a request its work dispatches runs the full pipeline.
/// Telemetry is the runtime's own. Internal: YAF's entry-point runtimes use it; application code does not.
/// </para>
/// </remarks>
internal sealed class EntryPointPipeline
{
    private readonly UnitOfWorkScope _unitOfWork;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan? _defaultTimeout;

    public EntryPointPipeline(UnitOfWorkScope unitOfWork, TimeProvider timeProvider, IOptions<PipelineOptions> options)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(options);
        _unitOfWork = unitOfWork;
        _timeProvider = timeProvider;
        _defaultTimeout = options.Value.DefaultTimeout;
    }

    /// <summary>Runs <paramref name="work"/> for <paramref name="payload"/> through the pipeline.</summary>
    /// <param name="payload">The message or job payload whose strings the input guard reads; it is not changed.</param>
    /// <param name="handlerType">The handler's type, whose <see cref="TimeoutAttribute"/> sets the limit.</param>
    /// <param name="work">The handler's work, run inside the unit of work.</param>
    /// <param name="ct">The caller's cancellation; it passes unchanged.</param>
    /// <returns>The result of the work, or the failure of a step.</returns>
    public ValueTask<Result> RunAsync(
        object payload, Type handlerType, Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct) =>
        RunAsync(payload, handlerType, null, work, ct);

    /// <summary>Runs <paramref name="work"/> for <paramref name="payload"/> through the pipeline, within <paramref name="limit"/>.</summary>
    /// <param name="payload">The message or job payload whose strings the input guard reads; it is not changed.</param>
    /// <param name="handlerType">The handler's type, whose <see cref="TimeoutAttribute"/> sets the limit when <paramref name="limit"/> is
    /// <see langword="null"/>.</param>
    /// <param name="limit">The limit that overrides the handler's, such as a job row's; <see langword="null"/> for the handler's.</param>
    /// <param name="work">The handler's work, run inside the unit of work.</param>
    /// <param name="ct">The caller's cancellation; it passes unchanged.</param>
    /// <returns>The result of the work, or the failure of a step.</returns>
    public async ValueTask<Result> RunAsync(
        object payload, Type handlerType, TimeSpan? limit, Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct) =>
        (await RunGuardedAsync(payload, handlerType, limit, work, ct).ConfigureAwait(false)).Result;

    /// <summary>
    /// Runs <paramref name="work"/> for <paramref name="payload"/> through the pipeline, within <paramref name="limit"/>, and tells whether the
    /// input guard refused the payload, such as for a job runner that parks only that failure at once (<c>07</c> §1.1).
    /// </summary>
    /// <param name="payload">The message or job payload whose strings the input guard reads; it is not changed.</param>
    /// <param name="handlerType">The handler's type, whose <see cref="TimeoutAttribute"/> sets the limit when <paramref name="limit"/> is
    /// <see langword="null"/>.</param>
    /// <param name="limit">The limit that overrides the handler's, such as a job row's; <see langword="null"/> for the handler's.</param>
    /// <param name="work">The handler's work, run inside the unit of work.</param>
    /// <param name="ct">The caller's cancellation; it passes unchanged.</param>
    /// <returns>The result of the work, or the failure of a step; and <see langword="true"/> when that failure is the input guard's
    /// refusal, so the work did not run.</returns>
    public async ValueTask<(Result Result, bool Refused)> RunGuardedAsync(
        object payload, Type handlerType, TimeSpan? limit, Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(handlerType);
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            return await RunWithinLimitAsync(payload, handlerType, limit, work, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ConcurrencyConflictException)
        {
            return (Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()), false);
        }
        catch (DependencyUnavailableException)
        {
            return (Result.Failure(ApplicationErrors.DependencyUnavailable.ToError()), false);
        }
    }

    private async ValueTask<(Result Result, bool Refused)> RunWithinLimitAsync(
        object payload, Type handlerType, TimeSpan? limit, Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct)
    {
        var marked = handlerType.GetCustomAttribute<TimeoutAttribute>(inherit: false);
        if ((limit ?? (marked is null ? _defaultTimeout : TimeSpan.FromSeconds(marked.Seconds))) is not { } within)
        {
            return await GuardThenRunAsync(payload, work, ct).ConfigureAwait(false);
        }

        using var timeout = new CancellationTokenSource(within, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            return await GuardThenRunAsync(payload, work, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return (Result.Failure(ApplicationErrors.RequestTimeout.ToError()), false);
        }
    }

    private async ValueTask<(Result Result, bool Refused)> GuardThenRunAsync(
        object payload, Func<CancellationToken, ValueTask<Result>> work, CancellationToken ct)
    {
        var targets = Input.StringReader.InvalidTargets(payload);
        return targets.Count == 0
            ? (await _unitOfWork.RunAsync(work, ct).ConfigureAwait(false), false)
            : (Result.Failure(targets.Select(InputErrors.InvalidCharacters.At)), true);
    }
}
