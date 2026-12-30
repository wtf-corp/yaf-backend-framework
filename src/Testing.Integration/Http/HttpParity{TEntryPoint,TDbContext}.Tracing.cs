using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace YAF.Testing.Integration.Http;

// The case of the trace context (08 §7 item 1; 08 §3 Tracing; 12 §1).
public abstract partial class HttpParity<TEntryPoint, TDbContext>
{
    // The trace id and parent span id of an incoming traceparent, those of the W3C Trace Context examples.
    private const string IncomingTraceId = "0af7651916cd43dd8448eb211c80319c";
    private const string IncomingSpanId = "b7ad6b7169203331";

    /// <summary>Every response carries <c>traceresponse</c>, <c>00-&lt;trace id&gt;-&lt;span id&gt;-&lt;flags&gt;</c>: with an incoming
    /// <c>traceparent</c> its trace id and a span id of the server's own, for a <c>201</c>, a <c>200</c>, a problem and a refused request
    /// without a token alike, and a trace id of its own without one. No response carries <c>Request-Id</c> or an <c>X-Correlation-*</c>
    /// header. The factory's logging makes ASP.NET Core start an <see cref="System.Diagnostics.Activity"/> for each request.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task EveryResponseCarriesTraceresponse() => EveryResponseCarriesTraceresponseAsync();

    private async Task EveryResponseCarriesTraceresponseAsync()
    {
        using var client = NewCaller();
        using var anonymous = _factory.CreateClient();
        var traceparent = ("traceparent", $"00-{IncomingTraceId}-{IncomingSpanId}-01");
        var create = $"POST {HttpParityRoutes.Items}";
        using var created = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0501"}""", traceparent)
            .ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(IdOf(await BodyAsync(created, create, HttpStatusCode.Created, Json).ConfigureAwait(false), create));
        var unknown = HttpParityRoutes.ItemOf(Guid.Empty.ToString());

        using var read = await SendAsync(client, HttpMethod.Get, path, json: null, traceparent).ConfigureAwait(false);
        using var problem = await SendAsync(client, HttpMethod.Get, unknown, json: null, traceparent).ConfigureAwait(false);
        using var refused = await SendAsync(anonymous, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0502"}""", traceparent)
            .ConfigureAwait(false);
        using var fresh = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);

        foreach (var (response, request, traceId) in new[]
        {
            (created, $"{create} with a traceparent", IncomingTraceId),
            (read, $"GET {path} with a traceparent", IncomingTraceId),
            (problem, $"GET {unknown} with a traceparent", IncomingTraceId),
            (refused, $"POST {HttpParityRoutes.Items} without a token, with a traceparent", IncomingTraceId),
            (fresh, $"GET {path} without a traceparent", "[0-9a-f]{32}"),
        })
        {
            ExpectTraceresponse(response, request, traceId);
        }
    }

    // Requires traceresponse in the format of traceparent with the trace id, a span id other than the incoming one, and no correlation header.
    private static void ExpectTraceresponse(HttpResponseMessage response, string request, string traceId)
    {
        var actual = response.Headers.NonValidated.TryGetValues("traceresponse", out var values) ? values.ToString() : null;
        var correlation = string.Join(", ", response.Headers.NonValidated
            .Select(header => header.Key)
            .Where(name => name.Equals("Request-Id", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("X-Correlation-", StringComparison.OrdinalIgnoreCase)));
        if (actual is null || !Regex.IsMatch(actual, $"^00-{traceId}-[0-9a-f]{{16}}-[0-9a-f]{{2}}$", RegexOptions.None, TimeSpan.FromSeconds(1))
            || actual.Contains(IncomingSpanId, StringComparison.Ordinal) || correlation.Length > 0)
        {
            throw new YafAssertionException(
                $"{request}: expected traceresponse 00-{traceId}-<a span id of the server>-<flags> and no correlation header, got " +
                $"{actual ?? "no traceresponse"} and [{correlation}].");
        }
    }
}
