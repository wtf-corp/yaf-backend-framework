using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;

namespace Http.Tests.Limits;

// 08 §6 rows Request body and Request timeout, 08 §2 (499), 04 §3 row 3 (the code of a timeout). Each test starts the hosts it needs; the
// short timeouts come from configuration, so that no test waits for the default of 30 s.
public sealed class RequestLimitsTests : IAsyncDisposable
{
    private const int OneMegabyte = 1_048_576;

    private readonly TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task ABodyOverOneMegabyte_IsRefused()
    {
        var host = await StartAsync();

        using var response = await PostAsync(host, "/echo", OneMegabyte + 1);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task ABodyOverOneMegabyte_WithoutAContentLength_IsRefused()
    {
        var host = await StartAsync();
        // JsonContent declares no length, so HttpClient sends the body chunked, and the server finds the excess only while reading.
        using var body = JsonContent.Create(new string('a', OneMegabyte));

        using var response = await host.Client.PostAsync(new Uri("/echo", UriKind.Relative), body, TestContext.Current.CancellationToken);

        body.Headers.ContentLength.Should().BeNull();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task RequestSizeLimitOnTheEndpoint_Wins()
    {
        var host = await StartAsync();

        using var larger = await PostAsync(host, "/echo-larger", 2 * OneMegabyte);
        using var smaller = await PostAsync(host, "/echo-smaller", 2048);

        larger.StatusCode.Should().Be(HttpStatusCode.OK);
        smaller.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(smaller)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task ARequestPastTheTimeout_Is503RequestTimeout()
    {
        var host = await StartAsync(timeout: "00:00:00.200");

        using var response = await host.Client.GetAsync(new Uri("/waiting", UriKind.Relative), TestContext.Current.CancellationToken);
        await host.StopAsync();

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await CodeAsync(response)).Should().Be("core.request.timeout");
        host.Logs.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Warning && !IsHttpsPortWarning(entry));
    }

    [Fact]
    public async Task RequestTimeoutOnTheEndpoint_Wins()
    {
        var shortDefault = await StartAsync(timeout: "00:00:00.200");
        var defaults = await StartAsync();

        using var patient = await shortDefault.Client.GetAsync(new Uri("/patient", UriKind.Relative), TestContext.Current.CancellationToken);
        using var impatient = await defaults.Client.GetAsync(new Uri("/impatient", UriKind.Relative), TestContext.Current.CancellationToken);

        patient.StatusCode.Should().Be(HttpStatusCode.OK);
        impatient.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await CodeAsync(impatient)).Should().Be("core.request.timeout");
    }

    [Fact]
    public async Task AClientsCancellation_StaysA499WithoutAnErrorLog()
    {
        var host = await StartAsync();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var sending = host.Client.GetAsync(new Uri("/waiting", UriKind.Relative), cancel.Token);
        await _waiting.Task.ConfigureAwait(true);

        await cancel.CancelAsync();
        await sending.Awaiting(task => task).Should().ThrowAsync<OperationCanceledException>();
        var status = await _completed.Task.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await host.StopAsync();

        status.Should().Be(StatusCodes.Status499ClientClosedRequest);
        host.Logs.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Warning && !IsHttpsPortWarning(entry));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The one warning these checks leave out (the owner's decision on #2147): the host runs in Production over plain HTTP with no
    // HTTPS port, so the redirect middleware warns that it cannot redirect.
    private static bool IsHttpsPortWarning(LogEntry entry) =>
        entry.Category == "Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionMiddleware" && entry.EventId.Name == "FailedToDeterminePort";

    private static async Task<HttpResponseMessage> PostAsync(HttpTestHost host, string path, int bytes)
    {
        // A JSON string of the given size in bytes, quotes included.
        using var body = new StringContent($"\"{new string('a', bytes - 2)}\"", Encoding.UTF8, "application/json");
        return await host.Client.PostAsync(new Uri(path, UriKind.Relative), body, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false))
            .GetProperty("code").GetString();

    private async Task<HttpTestHost> StartAsync(string? timeout = null)
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            builder => builder.Configuration.AddInMemoryCollection(
                timeout is null ? [] : new Dictionary<string, string?> { ["Http:RequestTimeout"] = timeout }));
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }

    // Anonymous: these tests check the limits, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapPost("/echo", static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapPost("/echo-larger", [RequestSizeLimit(4 * OneMegabyte)] static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapPost("/echo-smaller", [RequestSizeLimit(1024)] static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapGet("/waiting", WaitForCancellationAsync);
        anonymous.MapGet("/patient", static async (CancellationToken ct) =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(600), ct).ConfigureAwait(false);
            return TypedResults.Ok();
        }).WithRequestTimeout(TimeSpan.FromSeconds(30));
        anonymous.MapGet("/impatient", static (CancellationToken ct) => new TaskCompletionSource().Task.WaitAsync(ct))
            .WithRequestTimeout(TimeSpan.FromMilliseconds(200));
    }

    private async Task WaitForCancellationAsync(HttpContext context, CancellationToken ct)
    {
        context.Response.OnCompleted(() =>
        {
            _completed.TrySetResult(context.Response.StatusCode);
            return Task.CompletedTask;
        });
        _waiting.TrySetResult();
        await new TaskCompletionSource().Task.WaitAsync(ct).ConfigureAwait(false);
    }
}
