using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace YAF.Http.Headers;

// 08 §6 row Headers, 09 §7 (output). The headers are written when the response starts, so that they also hold for a response that a later
// step writes, such as a problem document of the exception handler or a challenge of authentication.
internal sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<HttpOptions> options)
{
    private readonly SecurityHeadersOptions _headers = options.Value.SecurityHeaders;

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(static state =>
        {
            var (headers, response) = ((SecurityHeadersOptions, HttpResponse))state;
            response.Headers.XContentTypeOptions = "nosniff";
            response.Headers.ContentSecurityPolicy = headers.ContentSecurityPolicy;
            response.Headers["Referrer-Policy"] = headers.ReferrerPolicy;
            response.Headers["Permissions-Policy"] = headers.PermissionsPolicy;

            // A response that set its own Cache-Control keeps it. One with an ETag may be kept by the client, which must revalidate it.
            // On the exception path the platform's exception handler has written its own value and removed the ETag; its callback,
            // registered later, runs first, so the value of 08 §6 is written over it.
            if (string.IsNullOrEmpty(response.Headers.CacheControl) || response.HttpContext.Features.Get<IExceptionHandlerFeature>() is not null)
            {
                response.Headers.CacheControl = string.IsNullOrEmpty(response.Headers.ETag) ? "no-store" : "private, no-cache";
            }

            return Task.CompletedTask;
        }, (_headers, context.Response));
        return next(context);
    }
}
