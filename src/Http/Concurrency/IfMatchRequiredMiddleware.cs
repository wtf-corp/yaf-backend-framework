using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Http.Authorization;

namespace YAF.Http.Concurrency;

// 08 §3 Concurrency (Q2): a PUT, PATCH or DELETE of an endpoint that dispatches a [RequiresIfMatch] request, or of any endpoint that
// dispatches a request when Http:RequireIfMatch is on, must send If-Match. It runs after authorization and before binding, so a missing
// header is 412 whatever the body holds, and a weak or malformed one is refused by IfMatch's own parse rule. The comparison is the handler's.
internal sealed class IfMatchRequiredMiddleware(RequestDelegate next, IOptions<HttpOptions> options, IProblemDetailsMapper mapper)
{
    private readonly bool _requireIfMatch = options.Value.RequireIfMatch;

    public Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var request = context.GetEndpoint()?.Metadata.GetMetadata<DispatchedRequest>()?.RequestType;
        if (request is null
            || !(HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
            || !(_requireIfMatch || request.IsDefined(typeof(RequiresIfMatchAttribute), inherit: false)))
        {
            return next(context);
        }

        var values = context.Request.Headers.IfMatch;
        if (StringValues.IsNullOrEmpty(values))
        {
            return WriteAsync(context, HttpErrors.IfMatchRequired);
        }

        return values.Count == 1 && IfMatch.TryParse(values[0], out _) ? next(context) : WriteAsync(context, HttpErrors.MalformedRequest);
    }

    private Task WriteAsync(HttpContext context, ErrorDescriptor error) =>
        TypedResults.Problem(mapper.Map([error.ToError()], context)).ExecuteAsync(context);
}
