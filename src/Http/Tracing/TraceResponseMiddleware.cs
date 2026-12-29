using System.Diagnostics;
using Microsoft.AspNetCore.Http;

namespace YAF.Http.Tracing;

// 08 §3 row Tracing, 12 §1: each response carries traceresponse in the format of traceparent, 00-<trace id>-<span id>-<flags>, of the
// request's Activity, which continues an incoming traceparent (research §9 of plan 0038). For a W3C Activity that is its Id
// (System.Diagnostics.DiagnosticSource 11.0.1). With no Activity, or one of the hierarchical format, nothing is written. The Activity is
// taken here, where it is the one hosting started, and the header is written when the response starts, so that it also holds for a
// response that a later step writes, such as a problem document of the exception handler.
internal sealed class TraceResponseMiddleware(RequestDelegate next)
{
    private const string HeaderName = "traceresponse";

    public Task InvokeAsync(HttpContext context)
    {
        if (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity)
        {
            context.Response.OnStarting(static state =>
            {
                var (activity, response) = ((Activity, HttpResponse))state;
                response.Headers[HeaderName] = activity.Id;
                return Task.CompletedTask;
            }, (activity, context.Response));
        }

        return next(context);
    }
}
