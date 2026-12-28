using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using YAF.Application.Authorization;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Http;
using YAF.Persistence.EfCore;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Http;

/// <summary>
/// The HTTP parity suite (<c>08</c> §7 item 1; <c>15</c> §6): the same expectations, run against every host of the parity application,
/// whatever its HTTP style. Each case sends requests to the routes of <see cref="HttpParityRoutes"/> and compares the status, the headers
/// it names and the body with what the specification requires, so two hosts that pass answer alike.
/// </summary>
/// <remarks>
/// A derived class per host supplies the started factory of that host, and the suite's tests run on it. xUnit runs public classes only:
/// a host whose entry point is internal, as an application's types usually are, is run by a public test class whose tests each run one
/// case of the suite on a private derived class, as in the example. Each case acts as a new user in a new tenant
/// (<see cref="YafWebApplicationFactory{TEntryPoint, TDbContext}.NewTenant"/>), with a token of the factory's test issuer and one grant in
/// that tenant that is no permission of the app: it may work in the tenant (<c>09</c> §4) and is allowed nothing more. So the cases of one
/// host neither see nor disturb each other's data.
/// <para>
/// A problem document is compared member by member: its <c>type</c> is the app's <see cref="ProblemDetailsOptions.TypeBaseUri"/> and the
/// code, its <c>title</c> the reason phrase of its status, its <c>instance</c> the request's path, its <c>errors</c> the codes and targets
/// the case names, each without arguments; its <c>traceId</c> must be present, and its <c>detail</c> is the message of its first error.
/// Messages are not compared: clients match on codes (<c>03</c> §4). A failed expectation throws <see cref="YafAssertionException"/>
/// naming the request, what was expected and what came.
/// </para>
/// </remarks>
/// <typeparam name="TEntryPoint">The entry point of the host under test.</typeparam>
/// <typeparam name="TDbContext">The parity application's context.</typeparam>
/// <example>
/// <code>
/// public sealed class MinimalApisParity
/// {
///     [Fact]
///     public Task Create_Is201WithLocationAndBody() =&gt; RunAsync(suite =&gt; suite.CreateIs201WithLocationAndBody());
///
///     // The other cases likewise.
///
///     private static async Task RunAsync(Func&lt;Suite, Task&gt; check)
///     {
///         using var host = new YafWebApplicationFactory&lt;MinimalApisHost, ParityContext&gt;("parity");
///         await host.InitializeAsync();
///         await check(new Suite(host));
///     }
///
///     private sealed class Suite(YafWebApplicationFactory&lt;MinimalApisHost, ParityContext&gt; host)
///         : HttpParity&lt;MinimalApisHost, ParityContext&gt;(host);
/// }
/// </code>
/// </example>
public abstract partial class HttpParity<TEntryPoint, TDbContext>
    where TEntryPoint : class
    where TDbContext : YafDbContext
{
    private const string Json = "application/json";
    private const string ProblemJson = "application/problem+json";

    // The body of ValidationProbe with both members invalid: an empty name and a count below one.
    private const string InvalidProbe = """{"name":"","count":0}""";

    // A grant of no permission of the app: an authenticated caller must hold a grant in its tenant to work there (09 §4).
    private static readonly PermissionGrant s_member = new("http-parity", "member");

    private readonly YafWebApplicationFactory<TEntryPoint, TDbContext> _factory;

    /// <summary>Initializes the suite for the host of <paramref name="factory"/>.</summary>
    /// <param name="factory">The started factory of the host the requests are sent to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    protected HttpParity(YafWebApplicationFactory<TEntryPoint, TDbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    /// <summary><c>POST /items</c> is <c>201 Created</c>, with the new item's id as the body and its path in <c>Location</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task CreateIs201WithLocationAndBody() => CreateIs201WithLocationAndBodyAsync();

    private async Task CreateIs201WithLocationAndBodyAsync()
    {
        using var client = NewCaller();

        using var response = await SendAsync(
            client, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0001","description":"Made by the suite."}""").ConfigureAwait(false);

        var request = $"POST {HttpParityRoutes.Items}";
        var body = await BodyAsync(response, request, HttpStatusCode.Created, Json).ConfigureAwait(false);
        var id = IdOf(body, request);
        ExpectBody(request, body, new JsonObject { ["id"] = id });
        ExpectHeader(response, request, "Location", HttpParityRoutes.ItemOf(id));
    }

    /// <summary><c>GET /items/{id}</c> is <c>200 OK</c>, with the item as the body and its version, quoted, in <c>ETag</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task GetIs200() => GetIs200Async();

    private async Task GetIs200Async()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0002", "Read by the suite.").ConfigureAwait(false);

        var path = HttpParityRoutes.ItemOf(id);
        using var response = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);

        var request = $"GET {path}";
        var body = await BodyAsync(response, request, HttpStatusCode.OK, Json).ConfigureAwait(false);
        var version = VersionOf(response, request);
        ExpectBody(request, body, new JsonObject
        {
            ["id"] = id,
            ["name"] = "Parity item 0002",
            ["description"] = "Read by the suite.",
            ["version"] = new JsonObject { ["value"] = version.ToString() },
        });
    }

    /// <summary><c>DELETE /items/{id}</c> is <c>204 No Content</c> without a body, and the item is gone: its <c>GET</c> is then
    /// <c>404</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task DeleteIs204() => DeleteIs204Async();

    private async Task DeleteIs204Async()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0003", description: null).ConfigureAwait(false);

        var path = HttpParityRoutes.ItemOf(id);
        using var response = await SendAsync(client, HttpMethod.Delete, path).ConfigureAwait(false);

        await ExpectNoContentAsync(response, $"DELETE {path}").ConfigureAwait(false);
        using var after = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        await ExpectProblemAsync(after, $"GET {path} after its DELETE", HttpStatusCode.NotFound, path, ("parity.not_found", null))
            .ConfigureAwait(false);
    }

    /// <summary>The probe of each error kind answers with the status of that kind (<c>03</c> §4) and a problem document with the code of
    /// the probe's error.</summary>
    /// <param name="kind">The kind of the error the probe fails with; any kind but <see cref="ErrorKind.Validation"/>.</param>
    /// <returns>A task that completes when the check has run.</returns>
    [Theory]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EachErrorKindHasItsStatusAndCode(ErrorKind kind) => EachErrorKindHasItsStatusAndCodeAsync(kind);

    private async Task EachErrorKindHasItsStatusAndCodeAsync(ErrorKind kind)
    {
        using var client = NewCaller();
        var path = HttpParityRoutes.ErrorProbe(kind);

        using var response = await SendAsync(client, HttpMethod.Post, path).ConfigureAwait(false);

        var (status, code) = Expected(kind);
        await ExpectProblemAsync(response, $"POST {path}", status, path, (code, null)).ConfigureAwait(false);
    }

    /// <summary>A request its validator refuses is <c>400</c> with one error per invalid member, each naming its member as the target, in
    /// the order of the validator's rules; the first decides the problem's code.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ValidationErrorsNameTheirTargets() => ValidationErrorsNameTheirTargetsAsync();

    private async Task ValidationErrorsNameTheirTargetsAsync()
    {
        using var client = NewCaller();

        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.ValidationProbe, InvalidProbe).ConfigureAwait(false);

        await ExpectProblemAsync(
            response,
            $"POST {HttpParityRoutes.ValidationProbe}",
            HttpStatusCode.BadRequest,
            HttpParityRoutes.ValidationProbe,
            ("parity.name_required", "name"),
            ("parity.count_not_positive", "count")).ConfigureAwait(false);
    }

    /// <summary>Every problem document carries the code of its deciding error and the W3C trace id of its request, a different one per
    /// request.</summary>
    /// <param name="kind">The kind of the error the probe fails with; <see cref="ErrorKind.Validation"/> sends
    /// <see cref="HttpParityRoutes.ValidationProbe"/> with an invalid body.</param>
    /// <returns>A task that completes when the check has run.</returns>
    [Theory]
    [InlineData(ErrorKind.Validation)]
    [InlineData(ErrorKind.Unauthenticated)]
    [InlineData(ErrorKind.Forbidden)]
    [InlineData(ErrorKind.NotFound)]
    [InlineData(ErrorKind.Conflict)]
    [InlineData(ErrorKind.PreconditionFailed)]
    [InlineData(ErrorKind.RateLimited)]
    [InlineData(ErrorKind.Unavailable)]
    [InlineData(ErrorKind.Failure)]
    public Task EveryProblemHasTraceIdAndCode(ErrorKind kind) => EveryProblemHasTraceIdAndCodeAsync(kind);

    private async Task EveryProblemHasTraceIdAndCodeAsync(ErrorKind kind)
    {
        using var client = NewCaller();
        var (path, body) = kind == ErrorKind.Validation
            ? (HttpParityRoutes.ValidationProbe, InvalidProbe)
            : (HttpParityRoutes.ErrorProbe(kind), null);

        using var first = await SendAsync(client, HttpMethod.Post, path, body).ConfigureAwait(false);
        using var second = await SendAsync(client, HttpMethod.Post, path, body).ConfigureAwait(false);

        var request = $"POST {path}";
        var (firstTrace, firstCode) = await TraceAndCodeAsync(first, request).ConfigureAwait(false);
        var (secondTrace, secondCode) = await TraceAndCodeAsync(second, request).ConfigureAwait(false);
        if (firstTrace == secondTrace || firstCode != secondCode)
        {
            throw new YafAssertionException(
                $"{request}: expected the same code with a trace id per request, got '{firstCode}' with {firstTrace} and " +
                $"'{secondCode}' with {secondTrace}.");
        }
    }

    // The status of each kind (03 §4) and the code of its probe's error in the parity application.
    private static (HttpStatusCode Status, string Code) Expected(ErrorKind kind) => kind switch
    {
        ErrorKind.Unauthenticated => (HttpStatusCode.Unauthorized, "parity.unauthenticated"),
        ErrorKind.Forbidden => (HttpStatusCode.Forbidden, "parity.forbidden"),
        ErrorKind.NotFound => (HttpStatusCode.NotFound, "parity.nothing_found"),
        ErrorKind.Conflict => (HttpStatusCode.Conflict, "parity.conflict"),
        ErrorKind.PreconditionFailed => (HttpStatusCode.PreconditionFailed, "parity.precondition_failed"),
        ErrorKind.RateLimited => (HttpStatusCode.TooManyRequests, "parity.rate_limited"),
        ErrorKind.Unavailable => (HttpStatusCode.ServiceUnavailable, "parity.unavailable"),
        _ => (HttpStatusCode.InternalServerError, "parity.failure"),
    };

    // A client of the host acting as a new user in a new tenant. The user holds only the member grant, so it may work in the tenant
    // (09 §4) and holds no permission of the app.
    private HttpClient NewCaller()
    {
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, tenant, [s_member]);
        return _factory.CreateClient().As(user, tenant);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? json = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, Json);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // Creates an item through the host and returns its id, as the body of the 201 holds it.
    private static async Task<string> CreateAsync(HttpClient client, string name, string? description)
    {
        var json = new JsonObject { ["name"] = name, ["description"] = description }.ToJsonString();
        using var response = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, json).ConfigureAwait(false);
        var request = $"POST {HttpParityRoutes.Items}";
        return IdOf(await BodyAsync(response, request, HttpStatusCode.Created, Json).ConfigureAwait(false), request);
    }

    // Requires the status and the media type, and returns the body.
    private static async Task<JsonNode?> BodyAsync(HttpResponseMessage response, string request, HttpStatusCode status, string mediaType)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var actualType = response.Content.Headers.ContentType?.MediaType;
        if (response.StatusCode != status || actualType != mediaType)
        {
            throw new YafAssertionException(
                $"{request}: expected {(int)status} with {mediaType}, got {(int)response.StatusCode} with {actualType ?? "no content type"}: {text}");
        }

        return JsonNode.Parse(text);
    }

    private static async Task ExpectNoContentAsync(HttpResponseMessage response, string request)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NoContent || text.Length > 0)
        {
            throw new YafAssertionException($"{request}: expected 204 without a body, got {(int)response.StatusCode}: {text}");
        }
    }

    // The body's id, a GUID as text.
    private static string IdOf(JsonNode? body, string request) =>
        body?["id"] is JsonValue value && value.TryGetValue<string>(out var id) && Guid.TryParse(id, out _)
            ? id
            : throw new YafAssertionException($"{request}: expected a body with the id of the item as a GUID, got {body?.ToJsonString()}.");

    // The version in the response's ETag: the GUID of the item's version in the format "N", quoted and strong (08 §3).
    private static Guid VersionOf(HttpResponseMessage response, string request)
    {
        var tag = response.Headers.ETag;
        return tag is { IsWeak: false } && tag.Tag.Length == 34 && Guid.TryParseExact(tag.Tag[1..^1], "N", out var version)
            ? version
            : throw new YafAssertionException(
                $"{request}: expected a strong ETag with the item's version in the format \"N\", got {tag?.ToString() ?? "none"}.");
    }

    private static void ExpectHeader(HttpResponseMessage response, string request, string name, string expected)
    {
        var actual = response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;
        if (actual != expected)
        {
            throw new YafAssertionException($"{request}: expected {name}: {expected}, got {actual ?? "no such header"}.");
        }
    }

    private static void ExpectBody(string request, JsonNode? actual, JsonNode expected)
    {
        if (!JsonNode.DeepEquals(actual, expected))
        {
            throw new YafAssertionException($"{request}: expected the body {expected.ToJsonString()}, got {actual?.ToJsonString()}.");
        }
    }

    // Requires a problem document of the status whose errors are those given, in order, each with its target (03 §4).
    private async Task ExpectProblemAsync(
        HttpResponseMessage response, string request, HttpStatusCode status, string path, params (string Code, string? Target)[] errors)
    {
        var body = await BodyAsync(response, request, status, ProblemJson).ConfigureAwait(false);
        var trace = body?["traceId"] is JsonValue traceId && traceId.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;
        var actualErrors = body?["errors"] as JsonArray;
        if (trace is null || actualErrors is null || actualErrors.Count != errors.Length)
        {
            throw new YafAssertionException($"{request}: expected a trace id and {errors.Length} error(s), got {body?.ToJsonString()}.");
        }

        var typeBase = _factory.Services.GetRequiredService<IOptions<ProblemDetailsOptions>>().Value.TypeBaseUri.AbsoluteUri;
        var expected = new JsonObject
        {
            ["type"] = typeBase + errors[0].Code,
            ["title"] = ReasonPhrases.GetReasonPhrase((int)status),
            ["status"] = (int)status,
            ["detail"] = actualErrors[0]?["message"]?.DeepClone(),
            ["instance"] = path,
            ["code"] = errors[0].Code,
            ["traceId"] = trace,
            ["errors"] = new JsonArray([.. errors.Select((error, index) => new JsonObject
            {
                ["code"] = error.Code,
                ["message"] = actualErrors[index]?["message"]?.DeepClone(),
                ["target"] = error.Target,
                ["arguments"] = new JsonObject(),
            })]),
        };
        ExpectBody(request, body, expected);
    }

    // The trace id and the code of a problem document, each required.
    private static async Task<(string Trace, string Code)> TraceAndCodeAsync(HttpResponseMessage response, string request)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var body = response.Content.Headers.ContentType?.MediaType == ProblemJson ? JsonNode.Parse(text) : null;
        var trace = body?["traceId"]?.GetValue<string>();
        var code = body?["code"]?.GetValue<string>();
        var firstError = body?["errors"]?[0]?["code"]?.GetValue<string>();
        return trace is not { Length: 32 } || !trace.All(char.IsAsciiHexDigitLower) || string.IsNullOrEmpty(code) || code != firstError
            ? throw new YafAssertionException(
                $"{request}: expected a problem document with a W3C trace id (32 lower-case hex digits) and the code of its first " +
                $"error, got {(int)response.StatusCode}: {text}")
            : (trace, code);
    }
}
