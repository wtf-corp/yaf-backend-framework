using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace YAF.Testing.Integration.Http;

// The cases of versions and replays (08 §7 item 1; 08 §3 Concurrency and Idempotency).
public abstract partial class HttpParity<TEntryPoint, TDbContext>
{
    private const string VersionMismatch = "core.concurrency.version_mismatch";
    private const string IfMatchRequired = "core.request.if_match_required";
    private const string KeyReused = "core.idempotency.key_reused";
    private const string MalformedKey = "core.idempotency.malformed_key";
    private const string IdempotencyKey = "Idempotency-Key";

    // The body of PUT /items/{id}.
    private const string Replacement = """{"name":"Parity item 0302","description":"Replaced by the suite."}""";

    /// <summary><c>PUT /items/{id}</c> with the <c>ETag</c> of its <c>GET</c> in <c>If-Match</c> is <c>204</c>; the item then has the new
    /// name and description and another <c>ETag</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task IfMatchWithTheCurrentTagReplaces() => IfMatchWithTheCurrentTagReplacesAsync();

    private async Task IfMatchWithTheCurrentTagReplacesAsync()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0301", "Made by the suite.").ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(id);
        var tag = await TagOfAsync(client, path).ConfigureAwait(false);

        using (var response = await SendAsync(client, HttpMethod.Put, path, Replacement, ("If-Match", tag)).ConfigureAwait(false))
        {
            await ExpectNoContentAsync(response, $"PUT {path} with If-Match: {tag}").ConfigureAwait(false);
        }

        await ExpectItemAsync(client, id, "Parity item 0302", "Replaced by the suite.", "after its PUT").ConfigureAwait(false);
        var after = await TagOfAsync(client, path).ConfigureAwait(false);
        if (after == tag)
        {
            throw new YafAssertionException($"GET {path} after its PUT: expected another ETag than {tag}, got the same.");
        }
    }

    /// <summary><c>PUT /items/{id}</c> with an <c>If-Match</c> that the item's last change made stale is <c>412</c> with
    /// <c>core.concurrency.version_mismatch</c>, and the item keeps the change.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AStaleIfMatchIs412VersionMismatch() => AStaleIfMatchIs412VersionMismatchAsync();

    private async Task AStaleIfMatchIs412VersionMismatchAsync()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0303", "Made by the suite.").ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(id);
        var stale = await TagOfAsync(client, path).ConfigureAwait(false);
        using (var first = await SendAsync(client, HttpMethod.Put, path, Replacement, ("If-Match", stale)).ConfigureAwait(false))
        {
            await ExpectNoContentAsync(first, $"PUT {path} with If-Match: {stale}").ConfigureAwait(false);
        }

        using var response = await SendAsync(
            client, HttpMethod.Put, path, """{"name":"Parity item 0304","description":null}""", ("If-Match", stale)).ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"PUT {path} with the stale If-Match: {stale}", HttpStatusCode.PreconditionFailed, path, (VersionMismatch, null))
            .ConfigureAwait(false);
        await ExpectItemAsync(client, id, "Parity item 0302", "Replaced by the suite.", "after the refused PUT").ConfigureAwait(false);
    }

    /// <summary><c>PUT /items/{id}</c>, whose request is marked <c>[RequiresIfMatch]</c>, without <c>If-Match</c> is <c>412</c> with
    /// <c>core.request.if_match_required</c>, and the item is unchanged.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task NoIfMatchOnARequiresIfMatchRequestIs412IfMatchRequired() => NoIfMatchOnARequiresIfMatchRequestIs412IfMatchRequiredAsync();

    private async Task NoIfMatchOnARequiresIfMatchRequestIs412IfMatchRequiredAsync()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0305", "Made by the suite.").ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(id);

        using var response = await SendAsync(client, HttpMethod.Put, path, Replacement).ConfigureAwait(false);

        await ExpectProblemAsync(response, $"PUT {path} without If-Match", HttpStatusCode.PreconditionFailed, path, (IfMatchRequired, null))
            .ConfigureAwait(false);
        await ExpectItemAsync(client, id, "Parity item 0305", "Made by the suite.", "after the refused PUT").ConfigureAwait(false);
    }

    /// <summary><c>GET /items/{id}</c> with the item's <c>ETag</c> in <c>If-None-Match</c> is <c>304 Not Modified</c> with that <c>ETag</c>
    /// and no body.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task IfNoneMatchIs304() => IfNoneMatchIs304Async();

    private async Task IfNoneMatchIs304Async()
    {
        using var client = NewCaller();
        var id = await CreateAsync(client, "Parity item 0306", "Made by the suite.").ConfigureAwait(false);
        var path = HttpParityRoutes.ItemOf(id);
        var tag = await TagOfAsync(client, path).ConfigureAwait(false);

        using var response = await SendAsync(client, HttpMethod.Get, path, json: null, ("If-None-Match", tag)).ConfigureAwait(false);

        var request = $"GET {path} with If-None-Match: {tag}";
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.NotModified || text.Length > 0)
        {
            throw new YafAssertionException($"{request}: expected 304 without a body, got {(int)response.StatusCode}: {text}");
        }

        ExpectHeader(response, request, "ETag", tag);
    }

    /// <summary>A second <c>POST /submissions</c> with the same <c>Idempotency-Key</c> and body answers byte for byte as the first did:
    /// the same status, <c>Location</c>, media type and body; and only one item is created.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AReplayIsTheFirstAnswerByteForByte() => AReplayIsTheFirstAnswerByteForByteAsync();

    private async Task AReplayIsTheFirstAnswerByteForByteAsync()
    {
        using var client = NewCaller();
        const string Body = """{"name":"Parity item 0307"}""";
        var key = $"parity-{Guid.CreateVersion7():N}";

        using var first = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Submissions, Body, (IdempotencyKey, key)).ConfigureAwait(false);
        using var replay = await SendAsync(client, HttpMethod.Post, HttpParityRoutes.Submissions, Body, (IdempotencyKey, key)).ConfigureAwait(false);

        var request = $"POST {HttpParityRoutes.Submissions} with {IdempotencyKey}: {key}";
        var answer = await AnswerAsync(first, request).ConfigureAwait(false);
        var replayed = await AnswerAsync(replay, $"{request}, replayed").ConfigureAwait(false);
        if (first.StatusCode != HttpStatusCode.Created || answer != replayed)
        {
            throw new YafAssertionException($"{request}: expected the replay to be the first 201 byte for byte, got {answer} then {replayed}.");
        }

        using var list = await SendAsync(client, HttpMethod.Get, HttpParityRoutes.Items).ConfigureAwait(false);
        var listed = $"GET {HttpParityRoutes.Items} after the replay";
        var items = (await BodyAsync(list, listed, HttpStatusCode.OK, Json).ConfigureAwait(false))?["items"];
        if (items is not JsonArray { Count: 1 })
        {
            throw new YafAssertionException($"{listed}: expected one item, got {items?.ToJsonString()}.");
        }
    }

    /// <summary>A second <c>POST /submissions</c> with the same <c>Idempotency-Key</c> and another body is <c>409</c> with
    /// <c>core.idempotency.key_reused</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AReplayWithAnotherPayloadIs409KeyReused() => AReplayWithAnotherPayloadIs409KeyReusedAsync();

    private async Task AReplayWithAnotherPayloadIs409KeyReusedAsync()
    {
        using var client = NewCaller();
        var key = $"parity-{Guid.CreateVersion7():N}";
        var request = $"POST {HttpParityRoutes.Submissions} with {IdempotencyKey}: {key}";
        using (var first = await SendAsync(
            client, HttpMethod.Post, HttpParityRoutes.Submissions, """{"name":"Parity item 0308"}""", (IdempotencyKey, key)).ConfigureAwait(false))
        {
            await BodyAsync(first, request, HttpStatusCode.Created, Json).ConfigureAwait(false);
        }

        using var response = await SendAsync(
            client, HttpMethod.Post, HttpParityRoutes.Submissions, """{"name":"Parity item 0309"}""", (IdempotencyKey, key)).ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"{request} and another body", HttpStatusCode.Conflict, HttpParityRoutes.Submissions, (KeyReused, null)).ConfigureAwait(false);
    }

    /// <summary><c>POST /submissions</c> with an <c>Idempotency-Key</c> that is not 1 to 128 visible ASCII characters is <c>400</c> with
    /// <c>core.idempotency.malformed_key</c>.</summary>
    /// <returns>A task that completes when the check has run.</returns>
    [Fact]
    public Task AMalformedKeyIs400() => AMalformedKeyIs400Async();

    private async Task AMalformedKeyIs400Async()
    {
        using var client = NewCaller();
        var key = $"parity key {Guid.CreateVersion7():N}"; // The space makes it malformed.

        using var response = await SendAsync(
            client, HttpMethod.Post, HttpParityRoutes.Submissions, """{"name":"Parity item 0310"}""", (IdempotencyKey, key)).ConfigureAwait(false);

        await ExpectProblemAsync(
            response, $"POST {HttpParityRoutes.Submissions} with {IdempotencyKey}: {key}", HttpStatusCode.BadRequest, HttpParityRoutes.Submissions,
            (MalformedKey, null)).ConfigureAwait(false);
    }

    // Sends the request with one header, as given: the header is not validated, so a malformed value reaches the host.
    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string? json, (string Name, string Value) header)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, Json);
        }

        request.Headers.TryAddWithoutValidation(header.Name, header.Value);
        return await client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // The ETag of the item's GET, as sent.
    private static async Task<string> TagOfAsync(HttpClient client, string path)
    {
        using var response = await SendAsync(client, HttpMethod.Get, path).ConfigureAwait(false);
        var request = $"GET {path}";
        await BodyAsync(response, request, HttpStatusCode.OK, Json).ConfigureAwait(false);
        _ = VersionOf(response, request);
        return response.Headers.ETag!.ToString();
    }

    // The status, the Location, the media type and the body's bytes of an answer, as one text to compare.
    private static async Task<string> AnswerAsync(HttpResponseMessage response, string request)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var location = response.Headers.Location?.OriginalString ?? "no Location";
        var type = response.Content.Headers.ContentType;
        return bytes.Length == 0
            ? throw new YafAssertionException($"{request}: expected a body, got {(int)response.StatusCode} without one.")
            : $"{(int)response.StatusCode} {location} {type?.ToString() ?? "no content type"} {Convert.ToHexString(bytes)}";
    }
}
