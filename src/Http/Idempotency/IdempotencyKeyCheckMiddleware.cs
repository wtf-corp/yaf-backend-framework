using Microsoft.AspNetCore.Http;

namespace YAF.Http.Idempotency;

// 08 §1 and §3 Idempotency (deviation 5): the execution context takes the Idempotency-Key of a POST as sent; this step, after authorization
// and the If-Match check, refuses a key that is not one value of 1 to 128 visible ASCII characters, so 401, 403 and 429 come first.
internal sealed class IdempotencyKeyCheckMiddleware(RequestDelegate next, IProblemDetailsMapper mapper)
{
    private const string Header = "Idempotency-Key";

    private const int MaxLength = 128;

    public Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) || !context.Request.Headers.TryGetValue(Header, out var values))
        {
            return next(context);
        }

        return values.Count == 1 && IsWellFormed(values[0])
            ? next(context)
            : TypedResults.Problem(mapper.Map([HttpErrors.MalformedIdempotencyKey.ToError()], context)).ExecuteAsync(context);
    }

    private static bool IsWellFormed(string? key) =>
        key is { Length: > 0 and <= MaxLength } && key.All(static character => character is >= '!' and <= '~');
}
