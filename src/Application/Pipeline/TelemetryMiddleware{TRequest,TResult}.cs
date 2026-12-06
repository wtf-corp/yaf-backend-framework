using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace YAF.Application.Pipeline;

/// <summary>
/// The outermost step of the default pipeline: runs the rest in an activity <c>yaf.request {RequestName}</c> of source
/// <c>YAF.Application</c>, records <c>yaf.request.duration</c> (s; request name, kind, outcome), and logs <c>Handling</c>,
/// <c>Handled</c> and <c>Failed {ErrorCodes}</c> (event ids 1001–1003) with the request's name and error codes only. The activity carries
/// <c>yaf.correlation_id</c> and <c>yaf.tenant_id</c> of the execution context, when there is one (<c>12</c> §1). A request marked
/// <see cref="LogPayloadAttribute"/> is also logged at <c>Debug</c> (event 1004 <c>Payload</c>) through <see cref="IRedactingFormatter"/>,
/// only when a formatter is registered. When the formatter throws, the request runs without that record.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResult">The request's result type.</typeparam>
/// <remarks>
/// The outcome is <c>success</c>, the kind of the first error (<c>validation</c>, <c>not_found</c>, …) or <c>exception</c>. The status is
/// <see cref="ActivityStatusCode.Error"/> only for an exception and for a <see cref="ErrorKind.Failure"/> or
/// <see cref="ErrorKind.Unavailable"/> error (<c>12</c> §4). An exception is rethrown unchanged and not logged: the entry point that
/// finally handles it logs it, once (over HTTP, <c>YafExceptionHandler</c>).
/// </remarks>
public sealed class TelemetryMiddleware<TRequest, TResult> : IRequestMiddleware<TRequest, TResult>
    where TRequest : IRequest<TResult>
    where TResult : IResult
{
    private static readonly string s_name = TelemetryMiddleware.RequestName(typeof(TRequest));

    private static readonly string s_kind = typeof(ICommand<TResult>).IsAssignableFrom(typeof(TRequest)) ? "command"
        : typeof(IQuery<TResult>).IsAssignableFrom(typeof(TRequest)) ? "query"
        : "request";

    private static readonly bool s_logPayload = TelemetryMiddleware.LogsPayload(typeof(TRequest));

    private static readonly Func<TRequest, object> s_payload = TelemetryMiddleware.PayloadOf<TRequest>();

    private readonly ILogger<TelemetryMiddleware<TRequest, TResult>> _logger;
    private readonly YafActivity _yafActivity;
    private readonly IExecutionContextAccessor _accessor;
    private readonly Meter _meter;
    private readonly Histogram<double> _duration;
    private readonly IRedactingFormatter? _formatter;

    /// <summary>Creates the middleware; the dispatcher creates it per request from the scope.</summary>
    /// <param name="logger">The logger of the three request events.</param>
    /// <param name="meterFactory">The factory of meter <c>YAF.Application</c>.</param>
    /// <param name="yafActivity">Sets the span's attributes through the redaction policy.</param>
    /// <param name="accessor">The accessor of the execution context whose correlation id and tenant the span carries.</param>
    /// <param name="formatter">Formats a request marked <see cref="LogPayloadAttribute"/>; without one, no payload is logged.</param>
    public TelemetryMiddleware(
        ILogger<TelemetryMiddleware<TRequest, TResult>> logger,
        IMeterFactory meterFactory,
        YafActivity yafActivity,
        IExecutionContextAccessor accessor,
        IRedactingFormatter? formatter = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(meterFactory);
        ArgumentNullException.ThrowIfNull(yafActivity);
        ArgumentNullException.ThrowIfNull(accessor);
        _logger = logger;
        _yafActivity = yafActivity;
        _accessor = accessor;
        _formatter = formatter;
        _meter = TelemetryMiddleware.CreateMeter(meterFactory);
        _duration = _meter.CreateHistogram<double>(TelemetryCatalog.RequestDurationMetric, "s", "How long requests take in the pipeline.");
    }

    /// <summary>Runs the rest of the pipeline inside the request's activity and records its duration and outcome.</summary>
    /// <param name="request">The request; only its type is recorded, and its redacted text when it is marked <see cref="LogPayloadAttribute"/>.</param>
    /// <param name="next">The rest of the pipeline.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The result of <paramref name="next"/>, unchanged.</returns>
    public async ValueTask<TResult> InvokeAsync(TRequest request, RequestDelegate<TResult> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(next);
        using var activity = TelemetryMiddleware.Source.StartActivity(TelemetryCatalog.RequestSpan, ActivityKind.Internal);
        activity?.DisplayName = $"{TelemetryCatalog.RequestSpan} {s_name}";
        activity?.SetTag("yaf.request.kind", s_kind);
        if (activity is not null)
        {
            TagContext();
        }

        TelemetryMiddleware.Log.Handling(_logger, s_name);
        if (s_logPayload && _formatter is not null && _logger.IsEnabled(LogLevel.Debug) && TryFormat(_formatter, request) is { } payload)
        {
            TelemetryMiddleware.Log.Payload(_logger, s_name, payload);
        }

        var started = Stopwatch.GetTimestamp();
        var outcome = "exception";
        try
        {
            var result = await next(ct).ConfigureAwait(false);
            outcome = Record(activity, result);
            return result;
        }
        catch
        {
            activity?.SetTag("yaf.request.outcome", outcome);
            activity?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            _duration.Record(
                Stopwatch.GetElapsedTime(started).TotalSeconds,
                new("yaf.request.name", s_name),
                new("yaf.request.kind", s_kind),
                new("yaf.request.outcome", outcome));
        }
    }

    // Formats the payload, or returns null when the formatter fails: the request then runs as an unmarked one. The exception is not
    // logged, since its message may hold the value (12 §2 rule 3); an OutOfMemoryException is not caught.
    private static string? TryFormat(IRedactingFormatter formatter, TRequest request)
    {
        try
        {
            return formatter.Format(s_payload(request));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    // Tags the span with the correlation id and the tenant of the execution context, as Internal values; without a context, with neither.
    private void TagContext()
    {
        IExecutionContext context;
        try
        {
            context = _accessor.Current;
        }
        catch (MissingExecutionContextException)
        {
            return;
        }

        _yafActivity.SetTag("yaf.correlation_id", context.CorrelationId.ToString(), YafTaxonomy.Internal);
        if (context.TenantId is { } tenant)
        {
            _yafActivity.SetTag("yaf.tenant_id", tenant.ToString(), YafTaxonomy.Internal);
        }
    }

    private string Record(Activity? activity, TResult result)
    {
        if (result.IsSuccess)
        {
            activity?.SetTag("yaf.request.outcome", "success");
            TelemetryMiddleware.Log.Handled(_logger, s_name);
            return "success";
        }

        var outcome = TelemetryMiddleware.Outcome(result.Errors[0].Kind);
        var codes = string.Join(',', result.Errors.Select(error => error.Code));
        var severe = result.Errors.Any(error => error.Kind is ErrorKind.Failure or ErrorKind.Unavailable);
        activity?.SetTag("yaf.request.outcome", outcome);
        activity?.SetTag("yaf.error.codes", codes);
        if (severe)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
        }

        TelemetryMiddleware.Log.Failed(_logger, severe ? LogLevel.Error : LogLevel.Debug, s_name, codes);
        return outcome;
    }
}
