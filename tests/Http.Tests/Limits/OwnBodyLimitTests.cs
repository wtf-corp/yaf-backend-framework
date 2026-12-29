using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;

namespace Http.Tests.Limits;

// 08 §6 row Request body where the server offers no writable IHttpMaxRequestBodySizeFeature, as TestServer offers none (plan 0038
// research §11). This project has no TestServer package, so a startup filter that runs before the whole pipeline hides the feature of
// the Kestrel host, or replaces it with a read-only one, for each request. Kestrel's own limit of 30 MB stays underneath.
public sealed class OwnBodyLimitTests : IAsyncDisposable
{
    private const int OneMegabyte = 1_048_576;

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task NoServerFeature_ADeclaredLengthOverTheLimit_Is400Malformed()
    {
        var host = await StartAsync(static () => null);

        using var response = await PostAsync(host, "/echo", OneMegabyte + 1);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task NoServerFeature_AnUndeclaredLengthOverTheLimit_Is400Malformed()
    {
        var host = await StartAsync(static () => null);
        // JsonContent declares no length, so HttpClient sends the body chunked, and only reading it finds the excess.
        using var body = JsonContent.Create(new string('a', OneMegabyte));

        using var response = await host.Client.PostAsync(new Uri("/echo", UriKind.Relative), body, TestContext.Current.CancellationToken);

        body.Headers.ContentLength.Should().BeNull();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task AReadOnlyServerFeature_ADeclaredLengthOverTheLimit_Is400Malformed()
    {
        var host = await StartAsync(static () => new ReadOnlyBodySizeFeature());

        using var response = await PostAsync(host, "/echo", OneMegabyte + 1);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be("core.request.malformed");
    }

    [Fact]
    public async Task NoServerFeature_ABodyAtTheLimit_Binds()
    {
        var host = await StartAsync(static () => null);

        using var declared = await PostAsync(host, "/echo", OneMegabyte);
        using var chunked = JsonContent.Create(new string('a', OneMegabyte - 2));
        using var undeclared = await host.Client.PostAsync(new Uri("/echo", UriKind.Relative), chunked, TestContext.Current.CancellationToken);

        declared.StatusCode.Should().Be(HttpStatusCode.OK);
        (await declared.Content.ReadFromJsonAsync<int>(TestContext.Current.CancellationToken)).Should().Be(OneMegabyte - 2);
        chunked.Headers.ContentLength.Should().BeNull();
        undeclared.StatusCode.Should().Be(HttpStatusCode.OK);
        (await undeclared.Content.ReadFromJsonAsync<int>(TestContext.Current.CancellationToken)).Should().Be(OneMegabyte - 2);
    }

    [Fact]
    public async Task NoServerFeature_RequestSizeLimitOnTheEndpoint_Wins()
    {
        var host = await StartAsync(static () => null);

        using var larger = await PostAsync(host, "/echo-larger", 2 * OneMegabyte);
        using var unlimited = await PostAsync(host, "/echo-unlimited", 2 * OneMegabyte);
        using var smaller = await PostAsync(host, "/echo-smaller", 2048);
        using var chunked = JsonContent.Create(new string('a', 2048));
        using var smallerUndeclared = await host.Client.PostAsync(
            new Uri("/echo-smaller", UriKind.Relative), chunked, TestContext.Current.CancellationToken);

        larger.StatusCode.Should().Be(HttpStatusCode.OK);
        unlimited.StatusCode.Should().Be(HttpStatusCode.OK);
        smaller.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(smaller)).Should().Be("core.request.malformed");
        smallerUndeclared.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(smallerUndeclared)).Should().Be("core.request.malformed");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpTestHost host, string path, int bytes)
    {
        // A JSON string of the given size in bytes, quotes included.
        using var body = new StringContent($"\"{new string('a', bytes - 2)}\"", Encoding.UTF8, "application/json");
        return await host.Client.PostAsync(new Uri(path, UriKind.Relative), body, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false))
            .GetProperty("code").GetString();

    // Anonymous: these tests check the limit, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapPost("/echo", static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapPost("/echo-larger", [RequestSizeLimit(4 * OneMegabyte)] static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapPost("/echo-smaller", [RequestSizeLimit(1024)] static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
        anonymous.MapPost("/echo-unlimited", [DisableRequestSizeLimit] static (JsonElement body) => TypedResults.Ok(body.GetString()!.Length));
    }

    private async Task<HttpTestHost> StartAsync(Func<IHttpMaxRequestBodySizeFeature?> feature)
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            builder => builder.Services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new ServerFeatureFilter(feature))));
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }

    // Registered first, so it wraps every other startup filter and the application's pipeline: the framework sees the feature it sets.
    private sealed class ServerFeatureFilter(Func<IHttpMaxRequestBodySizeFeature?> feature) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Features.Set(feature());
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    // How a server presents a limit that can no longer be changed: it reports none and refuses a change.
    private sealed class ReadOnlyBodySizeFeature : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => true;

        public long? MaxRequestBodySize
        {
            get => null;
            set => throw new InvalidOperationException("The limit is read-only.");
        }
    }
}
