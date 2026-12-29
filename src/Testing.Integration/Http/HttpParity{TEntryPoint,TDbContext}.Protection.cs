using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Cors;
using YAF.Testing.Integration.Auth;

namespace YAF.Testing.Integration.Http;

// The cases of the protection defaults: rate limiting, the security and cache headers, CORS preflight and collection queries (08 §7 item 1;
// 08 §3 Collections; 08 §6).
public abstract partial class HttpParity<TEntryPoint, TDbContext>
{
    private const string RateLimitedCode = "core.request.rate_limited";
    private const string UnknownQueryParameter = "core.request.unknown_query_parameter";

    // An origin that no parity host lists in Cors:AllowedOrigins.
    private const string UnlistedOrigin = "https://unlisted.example";

    /// <summary>In a host of its own with <c>RateLimiting:PerPrincipal:PermitsPerMinute</c> and <c>RateLimiting:PerAddress:PermitsPerMinute</c>
    /// at 2, the third request in a minute of an authenticated caller, and of an anonymous one, is <c>429</c> with
    /// <c>core.request.rate_limited</c> and a <c>Retry-After</c> in seconds; the first two pass. The shared host keeps the limits the factory
    /// lifted.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task OverTheLimitIs429WithRetryAfter() => OverTheLimitIs429WithRetryAfterAsync();

    private async Task OverTheLimitIs429WithRetryAfterAsync()
    {
        using var host = HostWith(("RateLimiting:PerPrincipal:PermitsPerMinute", "2"), ("RateLimiting:PerAddress:PermitsPerMinute", "2"));
        using var caller = NewCaller(host);
        using var anonymous = host.CreateClient();

        await ExpectThirdIsLimitedAsync(caller, HttpParityRoutes.Items, "of a caller").ConfigureAwait(false);
        await ExpectThirdIsLimitedAsync(anonymous, HttpParityRoutes.AnonymousProbe, "without a token").ConfigureAwait(false);
    }

    /// <summary>Every response carries <c>X-Content-Type-Options: nosniff</c> and the configured <c>Content-Security-Policy</c>,
    /// <c>Referrer-Policy</c> and <c>Permissions-Policy</c>: a <c>201</c>, a <c>200</c>, a problem, a refused request without a token and
    /// an anonymous request alike.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task EveryResponseHasTheSecurityHeaders() => EveryResponseHasTheSecurityHeadersAsync();

    private async Task EveryResponseHasTheSecurityHeadersAsync()
    {
        using var client = NewCaller();
        using var anonymous = _factory.CreateClient();
        using var created = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0401"}""").ConfigureAwait(false);
        var create = $"POST {HttpParityRoutes.Items}";
        var path = HttpParityRoutes.ItemOf(IdOf(await BodyAsync(created, create, HttpStatusCode.Created, Json).ConfigureAwait(false), create));
        var unknown = HttpParityRoutes.ItemOf(Guid.Empty.ToString());

        using var read = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        using var problem = await SendAsync(client, HttpMethod.Get, unknown).ConfigureAwait(false);
        using var refused = await SendAsync(anonymous, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0402"}""")
            .ConfigureAwait(false);
        using var probe = await SendAsync(anonymous, HttpMethod.Get, HttpParityRoutes.AnonymousProbe).ConfigureAwait(false);

        var headers = _factory.Services.GetRequiredService<IOptions<HttpOptions>>().Value.SecurityHeaders;
        foreach (var (response, request) in new[]
        {
            (created, create),
            (read, $"GET {path}"),
            (problem, $"GET {unknown}"),
            (refused, $"POST {HttpParityRoutes.Items} without a token"),
            (probe, $"GET {HttpParityRoutes.AnonymousProbe} without a token"),
        })
        {
            ExpectHeader(response, request, "X-Content-Type-Options", "nosniff");
            ExpectHeader(response, request, "Content-Security-Policy", headers.ContentSecurityPolicy);
            ExpectHeader(response, request, "Referrer-Policy", headers.ReferrerPolicy);
            ExpectHeader(response, request, "Permissions-Policy", headers.PermissionsPolicy);
        }
    }

    /// <summary>A response without an <c>ETag</c> is <c>Cache-Control: no-store</c>: the list, a <c>201</c> and a problem.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task CacheControlWithoutETagIsNoStore() => CacheControlWithoutETagIsNoStoreAsync();

    private async Task CacheControlWithoutETagIsNoStoreAsync()
    {
        using var client = NewCaller();

        using var created = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Items, """{"name":"Parity item 0403"}""").ConfigureAwait(false);
        using var list = await SendAsync(client, HttpMethod.Get, HttpParityRoutes.Items).ConfigureAwait(false);
        using var problem = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.ConflictProbe).ConfigureAwait(false);

        ExpectCacheControl(created, $"POST {HttpParityRoutes.Items}", HttpStatusCode.Created, "no-store");
        ExpectCacheControl(list, $"GET {HttpParityRoutes.Items}", HttpStatusCode.OK, "no-store");
        ExpectCacheControl(problem, $"POST {HttpParityRoutes.ConflictProbe}", HttpStatusCode.Conflict, "no-store");
    }

    /// <summary>A response with an <c>ETag</c> is <c>Cache-Control: private, no-cache</c>: the item's <c>200</c> and its <c>304</c> to
    /// <c>If-None-Match</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task CacheControlWithETagIsPrivateNoCache() => CacheControlWithETagIsPrivateNoCacheAsync();

    private async Task CacheControlWithETagIsPrivateNoCacheAsync()
    {
        using var client = NewCaller();
        var path = HttpParityRoutes.ItemOf(await CreateAsync(client, "Parity item 0404", description: null).ConfigureAwait(false));

        using var read = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        var tag = read.Headers.ETag?.ToString() ?? string.Empty;
        using var unchanged = await SendAsync(client, HttpMethod.Get, path, json: null, ("If-None-Match", tag)).ConfigureAwait(false);

        ExpectCacheControl(read, $"GET {path}", HttpStatusCode.OK, "private, no-cache");
        ExpectCacheControl(unchanged, $"GET {path} with If-None-Match: {tag}", HttpStatusCode.NotModified, "private, no-cache");
    }

    /// <summary>A preflight of <c>POST /items</c> from the one origin the host lists in <c>Cors:AllowedOrigins</c> is <c>204</c> and
    /// allows that origin and the method, without credentials.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task APreflightFromAListedOriginIsAllowed() => APreflightFromAListedOriginIsAllowedAsync();

    private async Task APreflightFromAListedOriginIsAllowedAsync()
    {
        var origin = ListedOrigin();

        using var response = await PreflightAsync(origin).ConfigureAwait(false);

        var request = $"OPTIONS {HttpParityRoutes.Items} from {origin}";
        if (response.StatusCode != HttpStatusCode.NoContent || response.Headers.Contains("Access-Control-Allow-Credentials"))
        {
            throw new YafAssertionException(
                $"{request}: expected 204 without Access-Control-Allow-Credentials, got {(int)response.StatusCode} with {CorsHeaders(response)}.");
        }

        ExpectHeader(response, request, "Access-Control-Allow-Origin", origin);
        ExpectHeader(response, request, "Access-Control-Allow-Methods", "POST");
    }

    /// <summary>A preflight of <c>POST /items</c> from an origin the host does not list gets no <c>Access-Control-*</c> header, so a
    /// browser refuses the call.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task APreflightFromAnUnlistedOriginGetsNoCorsHeader() => APreflightFromAnUnlistedOriginGetsNoCorsHeaderAsync();

    private async Task APreflightFromAnUnlistedOriginGetsNoCorsHeaderAsync()
    {
        _ = ListedOrigin();

        using var response = await PreflightAsync(UnlistedOrigin).ConfigureAwait(false);

        var cors = CorsHeaders(response);
        if (cors.Length > 0)
        {
            throw new YafAssertionException($"OPTIONS {HttpParityRoutes.Items} from {UnlistedOrigin}: expected no CORS header, got {cors}.");
        }
    }

    /// <summary><c>GET /items</c> with a query parameter the list does not declare is <c>400</c> with
    /// <c>core.request.unknown_query_parameter</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AnUnknownQueryParameterIs400() => AnUnknownQueryParameterIs400Async();

    private async Task AnUnknownQueryParameterIs400Async()
    {
        using var client = NewCaller();
        var path = $"{HttpParityRoutes.Items}?colour=red";

        using var response = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);

        await ExpectProblemAsync(response, $"GET {path}", HttpStatusCode.BadRequest, HttpParityRoutes.Items, (UnknownQueryParameter, null))
            .ConfigureAwait(false);
    }

    /// <summary>In a host of its own with <c>Paging:MaxLimit</c> at 2, <c>GET /items</c> with the largest <c>limit</c> is <c>200</c> with
    /// two of the caller's three items and <c>hasMore</c>: the limit is clamped, not refused.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AHugePageSizeIsClamped() => AHugePageSizeIsClampedAsync();

    private async Task AHugePageSizeIsClampedAsync()
    {
        using var host = HostWith(("Paging:MaxLimit", "2"));
        using var client = NewCaller(host);
        await CreateAsync(client, "Parity item 0405", description: null).ConfigureAwait(false);
        await CreateAsync(client, "Parity item 0406", description: null).ConfigureAwait(false);
        await CreateAsync(client, "Parity item 0407", description: null).ConfigureAwait(false);

        var page = await PageAsync(client, $"limit={int.MaxValue}").ConfigureAwait(false);

        if (page.Ids.Count != 2 || !page.HasMore)
        {
            throw new YafAssertionException(
                $"GET {HttpParityRoutes.Items}?limit={int.MaxValue}: expected two of three items and hasMore, got {page.Ids.Count} and " +
                $"hasMore {page.HasMore}.");
        }
    }

    /// <summary><c>GET /items</c> with <c>limit=2</c>, then with the <c>nextCursor</c> it returned in <c>after</c>, lists each of the
    /// caller's three items once: the first page has two and <c>hasMore</c>, the last one has one, no <c>hasMore</c> and no
    /// <c>nextCursor</c>. Each page is <c>{ items, hasMore, nextCursor, totalCount }</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task ACursorPagesTheListToItsEnd() => ACursorPagesTheListToItsEndAsync();

    private async Task ACursorPagesTheListToItsEndAsync()
    {
        using var client = NewCaller();
        string[] created =
        [
            await CreateAsync(client, "Parity item 0408", description: null).ConfigureAwait(false),
            await CreateAsync(client, "Parity item 0409", description: null).ConfigureAwait(false),
            await CreateAsync(client, "Parity item 0410", description: null).ConfigureAwait(false),
        ];

        var first = await PageAsync(client, "limit=2").ConfigureAwait(false);
        var last = await PageAsync(client, $"limit=2&after={Uri.EscapeDataString(first.NextCursor ?? string.Empty)}").ConfigureAwait(false);

        string[] listed = [.. first.Ids, .. last.Ids];
        if (first is not { Ids.Count: 2, HasMore: true, NextCursor: not null } || last is not { Ids.Count: 1, HasMore: false, NextCursor: null }
            || !listed.Order(StringComparer.Ordinal).SequenceEqual(created.Order(StringComparer.Ordinal)))
        {
            throw new YafAssertionException(
                $"GET {HttpParityRoutes.Items}?limit=2 and its next page: expected two then one of the items [{string.Join(", ", created)}], " +
                $"got [{string.Join(", ", first.Ids)}] (hasMore {first.HasMore}) then [{string.Join(", ", last.Ids)}] (hasMore {last.HasMore}, " +
                $"nextCursor {last.NextCursor ?? "null"}).");
        }
    }

    // A host of its own over the factory's database, issuer and clock, with the settings given after the factory's.
    private WebApplicationFactory<TEntryPoint> HostWith(params (string Key, string Value)[] settings) =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection(settings.Select(setting => KeyValuePair.Create<string, string?>(setting.Key, setting.Value)))));

    // A client of the host acting as a new user in a new tenant, as NewCaller() does for the shared host.
    private HttpClient NewCaller(WebApplicationFactory<TEntryPoint> host)
    {
        var (user, tenant) = (UserId.New(), _factory.NewTenant());
        _factory.Auth.Privileges.Grant(user, tenant, [s_member]);
        return host.CreateClient().As(user, tenant);
    }

    // Requires that the first two requests succeed and the third is 429 with the problem of the limit and a Retry-After in seconds.
    private async Task ExpectThirdIsLimitedAsync(HttpClient client, string path, string who)
    {
        var request = $"GET {path} {who}";
        for (var permit = 1; permit <= 2; permit++)
        {
            using var passed = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
            if (!passed.IsSuccessStatusCode)
            {
                throw new YafAssertionException($"{request}, request {permit} of the 2 allowed: expected success, got {(int)passed.StatusCode}.");
            }
        }

        using var third = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);

        await ExpectProblemAsync(third, $"{request}, the third in a minute", HttpStatusCode.TooManyRequests, path, (RateLimitedCode, null))
            .ConfigureAwait(false);
        var raw = third.Headers.NonValidated.TryGetValues("Retry-After", out var values) ? values.ToString() : null;
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds < 1)
        {
            throw new YafAssertionException($"{request}, the third in a minute: expected Retry-After in whole seconds, got {raw ?? "none"}.");
        }
    }

    // Requires the status and the Cache-Control header as sent, and an ETag exactly when the value is private, no-cache.
    private static void ExpectCacheControl(HttpResponseMessage response, string request, HttpStatusCode status, string expected)
    {
        var actual = response.Headers.NonValidated.TryGetValues("Cache-Control", out var values) ? values.ToString() : null;
        var tagged = response.Headers.ETag is not null;
        if (response.StatusCode != status || actual != expected || tagged != (expected == "private, no-cache"))
        {
            throw new YafAssertionException(
                $"{request}: expected {(int)status} with Cache-Control: {expected}, got {(int)response.StatusCode} with " +
                $"{actual ?? "no Cache-Control"} and {(tagged ? "an" : "no")} ETag.");
        }
    }

    // The one origin the host lists in Cors:AllowedOrigins (T44, T45): a preflight case needs a policy that allows an origin.
    private string ListedOrigin()
    {
        var origins = _factory.Services.GetRequiredService<IOptions<YafCorsOptions>>().Value.AllowedOrigins;
        return origins is [var origin] && origin != "*" && origin != UnlistedOrigin
            ? origin
            : throw new YafAssertionException(
                $"Cors:AllowedOrigins: expected the host to list one origin, other than * and {UnlistedOrigin}, got [{string.Join(", ", origins)}].");
    }

    // A browser's preflight of POST /items with a JSON body from the origin, without a token: a preflight carries no credentials.
    private async Task<HttpResponseMessage> PreflightAsync(string origin)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Options, new Uri(HttpParityRoutes.Items, UriKind.Relative));
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // The response's Access-Control-* headers as text, empty when there are none.
    private static string CorsHeaders(HttpResponseMessage response) => string.Join(
        "; ",
        response.Headers.NonValidated
            .Where(header => header.Key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
            .Select(header => $"{header.Key}: {header.Value}"));

    // One page of the caller's items, its shape required: { items, hasMore, nextCursor, totalCount }, totalCount null.
    private static async Task<(IReadOnlyList<string> Ids, bool HasMore, string? NextCursor)> PageAsync(HttpClient client, string query)
    {
        var path = $"{HttpParityRoutes.Items}?{query}";
        using var response = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        var request = $"GET {path}";
        var body = await BodyAsync(response, request, HttpStatusCode.OK, Json).ConfigureAwait(false) as JsonObject;
        if (body is not { Count: 4 } || body["items"] is not JsonArray items || body["hasMore"] is not JsonValue hasMore
            || !hasMore.TryGetValue<bool>(out var more) || !body.ContainsKey("nextCursor") || !body.ContainsKey("totalCount")
            || body["totalCount"] is not null)
        {
            throw new YafAssertionException($"{request}: expected {{ items, hasMore, nextCursor, totalCount: null }}, got {body?.ToJsonString()}.");
        }

        var cursor = body["nextCursor"]?.GetValue<string>();
        return ([.. items.Select(item => IdOf(item, request))], more, cursor);
    }
}
