using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Buffering;

namespace YAF.Http.Logging;

/// <summary>
/// Writes the records the request's buffer holds back when the request ends with a status of 500 or above, whatever caused it: a
/// <c>Failure</c> or <c>Unavailable</c> result as much as a step that answered with one (<c>12</c> §2 rule 8; plan 0021, Q1). A status
/// below 500 leaves them to be dropped when the request ends. <c>UseYafHttp</c> installs it inside the exception handler, when
/// <c>AddYafHttpLogging</c> registered the buffer; an exception passes it, and <see cref="YafExceptionHandler"/> flushes the buffer before
/// it logs the exception, so each record is written once.
/// </summary>
internal sealed class LogBufferFlushMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        await next(context).ConfigureAwait(false);
        if (context.Response.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            context.RequestServices.GetService<PerRequestLogBuffer>()?.Flush();
        }
    }
}
