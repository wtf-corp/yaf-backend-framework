using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Options;
using YAF.Application.Errors;
using YAF.Core.Results;

namespace YAF.Http.Limits;

// 08 §6 rows Request body and Request timeout. It runs inside ASP.NET Core's request timeouts middleware, after routing, which has already
// applied an endpoint's own [RequestSizeLimit]; so it sets Http:MaxRequestBodyBytes only for an endpoint without one.
internal sealed class RequestLimitsMiddleware(RequestDelegate next, IOptions<HttpOptions> options, IProblemDetailsMapper mapper)
{
    private readonly long _maxRequestBodyBytes = options.Value.MaxRequestBodyBytes;

    public async Task InvokeAsync(HttpContext context)
    {
        var body = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (body is { IsReadOnly: false } && context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is null)
        {
            body.MaxRequestBodySize = _maxRequestBodyBytes;
        }

        // A declared length over the limit is refused here, as the server refuses it when the body is read: minimal API binding answers
        // the server's refusal with a bare 413 and not with the problem document of 08 §2.
        if (context.Request.ContentLength > body?.MaxRequestBodySize)
        {
            await WriteAsync(context, HttpErrors.MalformedRequest).ConfigureAwait(false);
            return;
        }

        try
        {
            await next(context).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!context.Response.HasStarted
            && context.Features.Get<IHttpRequestTimeoutFeature>()?.RequestTimeoutToken.IsCancellationRequested == true)
        {
            // The limit cancelled the request, not the client: the client's own cancellation goes on to the exception handler, which closes
            // it with 499 and no error log (08 §2).
            context.Response.Clear();
            await WriteAsync(context, ApplicationErrors.RequestTimeout).ConfigureAwait(false);
        }
    }

    private Task WriteAsync(HttpContext context, ErrorDescriptor error) =>
        TypedResults.Problem(mapper.Map([error.ToError()], context)).ExecuteAsync(context);
}
