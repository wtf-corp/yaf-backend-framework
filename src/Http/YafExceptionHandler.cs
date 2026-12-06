using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.Buffering;
using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;
using YAF.Core.Results;

namespace YAF.Http;

/// <summary>
/// Answers an exception that escaped an endpoint with a problem document (<c>08</c> §2): a <see cref="BadHttpRequestException"/>, which
/// includes a JSON body that could not be bound, is <see cref="HttpErrors.MalformedRequest"/>; any other exception is
/// <see cref="HttpErrors.Unhandled"/>, logged here once with the trace id, the one log of that exception over HTTP. Before that log it
/// flushes the records the request's buffer holds back, when <c>AddYafHttpLogging</c> registered one (<see cref="Logging.LogBufferingOptions"/>,
/// <c>12</c> §2 rule 8); a request that ends with a status of 500 or above without an exception is flushed by
/// <see cref="Logging.LogBufferFlushMiddleware"/>.
/// </summary>
/// <remarks>
/// It answers every exception it is given, so the exception handler middleware writes no diagnostics of its own. A request the client
/// cancelled never reaches it: the middleware closes it with 499 and logs it at <see cref="LogLevel.Debug"/> only.
/// </remarks>
internal sealed partial class YafExceptionHandler(
    IProblemDetailsMapper mapper, ILogger<YafExceptionHandler> logger, PerRequestLogBuffer? buffer = null) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(exception);
        ErrorDescriptor error;
        if (exception is BadHttpRequestException)
        {
            error = HttpErrors.MalformedRequest;
        }
        else
        {
            error = HttpErrors.Unhandled;
            buffer?.Flush();
            Log.Unhandled(logger, exception.GetType().ToString(), Activity.Current?.TraceId.ToHexString() ?? httpContext.TraceIdentifier, exception);
        }

        await TypedResults.Problem(mapper.Map([error.ToError()], httpContext)).ExecuteAsync(httpContext).ConfigureAwait(false);
        return true;
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.Unhandled, EventName = nameof(TelemetryCatalog.Unhandled), Level = LogLevel.Error, Message = "Unhandled {ExceptionType} in trace {TraceId}")]
        public static partial void Unhandled(ILogger logger, string exceptionType, string traceId, Exception exception);
    }
}
