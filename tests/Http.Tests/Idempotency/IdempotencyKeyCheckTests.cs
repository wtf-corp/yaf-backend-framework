using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Http;
using YAF.Http.Authorization;

namespace Http.Tests.Idempotency;

// 08 §1 and §3 Idempotency (deviation 5): the Idempotency-Key of a POST is checked after the rate limiter, authorization and If-Match, and
// refused unless it is one value of 1 to 128 visible ASCII characters. "/open" is anonymous: those tests check the key, not authorization.
public sealed class IdempotencyKeyCheckTests : IAsyncDisposable
{
    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task AKeyOver128Characters_IsMalformedIdempotencyKey()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/open", new string('k', 129));

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedIdempotencyKey.Code));
    }

    [Fact]
    public async Task AKeyWithAControlCharacter_IsMalformed()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/open", "order\t0001");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedIdempotencyKey.Code));
    }

    [Fact]
    public async Task AnEmptyKey_IsMalformedIdempotencyKey()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/open", string.Empty);

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedIdempotencyKey.Code));
    }

    [Fact]
    public async Task TwoKeyHeaders_IsMalformedIdempotencyKey()
    {
        // Each key alone passes the check.
        var host = await StartAsync();

        var response = await SendTwoKeyHeadersAsync(host, "/open", "order-0001", "order-0002");

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedIdempotencyKey.Code));
    }

    [Fact]
    public async Task AKeyOf128VisibleCharacters_PassesTheCheck()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/open", new string('~', 127) + "!");

        response.Should().Be((HttpStatusCode.OK, null));
    }

    [Fact]
    public async Task AMalformedKeyWithoutCredentials_Is401()
    {
        var host = await StartAsync();

        var response = await SendAsync(host, "/protected", new string('k', 129));

        response.Status.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AMalformedKeyOnAForbiddenRequest_Is403()
    {
        // The host's privilege source grants nothing, so the caller lacks the permission.
        var host = await StartAsync();

        var response = await SendAsync(host, "/protected", new string('k', 129), host.Issuer!.CreateToken());

        response.Status.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AMalformedKeyOverTheLimit_Is429()
    {
        // The limiter counts the first request, which the check then refuses; the second is over the limit before the key is read.
        var host = await StartAsync(rateLimited: true);

        var first = await SendAsync(host, "/open", new string('k', 129));
        var second = await SendAsync(host, "/open", new string('k', 129));

        first.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedIdempotencyKey.Code));
        second.Should().Be((HttpStatusCode.TooManyRequests, HttpErrors.RateLimited.Code));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Sends one POST and returns the status and the problem's code, or null for a response without a problem.
    private static async Task<(HttpStatusCode Status, string? Code)> SendAsync(HttpTestHost host, string path, string key, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative));
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key).Should().BeTrue();
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json")
        {
            return (response.StatusCode, null);
        }

        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.GetProperty("code").GetString());
    }

    // Writes the request to a socket: HttpClient joins two values into one header line, whose space the check refuses anyway. HTTP/1.0, so
    // that the server closes the connection after a body that is not chunked.
    private static async Task<(HttpStatusCode Status, string? Code)> SendTwoKeyHeadersAsync(HttpTestHost host, string path, string first, string second)
    {
        var address = host.Client.BaseAddress!;
        using var client = new TcpClient();
        await client.ConnectAsync(address.Host, address.Port, TestContext.Current.CancellationToken).ConfigureAwait(false);
        var stream = client.GetStream();
        var request = $"POST {path} HTTP/1.0\r\nHost: {address.Authority}\r\nIdempotency-Key: {first}\r\nIdempotency-Key: {second}\r\nContent-Length: 0\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), TestContext.Current.CancellationToken).ConfigureAwait(false);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var response = await reader.ReadToEndAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        var status = (HttpStatusCode)int.Parse(response.Split(' ')[1], CultureInfo.InvariantCulture);
        var body = response[(response.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        if (body.Length == 0)
        {
            return (status, null);
        }

        using var document = JsonDocument.Parse(body);
        return (status, document.RootElement.GetProperty("code").GetString());
    }

    private static void Map(WebApplication app)
    {
        app.MapPost("/open", static () => TypedResults.Ok()).AllowAnonymous();
        app.MapPost("/protected", static () => TypedResults.Ok()).RequirePermission("orders", "submit");
    }

    private async Task<HttpTestHost> StartAsync(bool rateLimited = false)
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            rateLimited
                ? static builder =>
                {
                    builder.Configuration.AddInMemoryCollection(
                        new Dictionary<string, string?> { ["RateLimiting:PerAddress:PermitsPerMinute"] = "1" });
                    builder.AddYafHttp(static http => http.AddRateLimiting());
                }
                : null);
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }
}
