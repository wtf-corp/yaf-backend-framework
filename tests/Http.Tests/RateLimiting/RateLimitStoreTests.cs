using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Http;
using YAF.Http.RateLimiting;
using YAF.Testing;

namespace Http.Tests.RateLimiting;

// 08 §6: counters are in memory per instance by default, and IRateLimitStore is the extension point for a shared store.
public sealed class RateLimitStoreTests : IAsyncDisposable
{
    private const string TenantA = "0193a5a0-0000-7000-8000-0000000000b1";

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task ARegisteredStore_DecidesEveryRequest()
    {
        var store = new ScriptedStore(static (partition, _) => partition == "tenant:" + TenantA
            ? RateLimitDecision.Refused(TimeSpan.FromSeconds(5))
            : RateLimitDecision.Allowed);
        var host = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1"), ("RateLimiting:PerTenant:PermitsPerMinute", "7")], store);

        using var first = await SendAsync(host, "/open");
        using var second = await SendAsync(host, "/open");
        using var tenant = await SendAsync(host, "/per-tenant", TenantA);

        // The store allows past the configured limit of one per address: the in-memory buckets are not consulted.
        (first.StatusCode, second.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
        tenant.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        store.Calls.Should().Equal(
            ("address:127.0.0.1", 1),
            ("address:127.0.0.1", 1),
            ("address:127.0.0.1", 1),
            ("tenant:" + TenantA, 7));
    }

    [Fact]
    public async Task TheDefault_IsInMemoryPerInstance()
    {
        var one = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1")]);
        var other = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1")]);

        using var first = await SendAsync(one, "/open");
        using var again = await SendAsync(one, "/open");
        using var elsewhere = await SendAsync(other, "/open");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        elsewhere.StatusCode.Should().Be(HttpStatusCode.OK);
        one.Services.GetRequiredService<IRateLimitStore>().Should().BeOfType<InMemoryRateLimitStore>()
            .And.NotBeSameAs(other.Services.GetRequiredService<IRateLimitStore>());
    }

    [Fact]
    public async Task AStoresRetryAfter_ReachesTheResponse()
    {
        var store = new ScriptedStore(static (_, _) => RateLimitDecision.Refused(TimeSpan.FromSeconds(41.2)));
        var host = await StartAsync([], store);

        using var refused = await SendAsync(host, "/open");

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        refused.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(42));
        (await ProblemAsync(refused)).GetProperty("code").GetString().Should().Be("core.request.rate_limited");
    }

    [Fact]
    [Control("S2")]
    public async Task AStoreThatThrows_FailsTheRequestClosed()
    {
        var store = new ScriptedStore(static (_, _) => throw new InvalidOperationException("Store unreachable."));
        var host = await StartAsync([], store);

        using var response = await SendAsync(host, "/open");
        await host.StopAsync();

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        host.Logs.Entries.Should().ContainSingle(static entry => entry.Exception != null)
            .Which.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("Store unreachable.");
        host.Logs.Entries.Should().ContainSingle(static entry => entry.Level >= LogLevel.Error);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpTestHost host, string path, string? tenant = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenant);
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);

    private static void Map(WebApplication app) => app.MapGet("/open", static () => "open").AllowAnonymous();

    private static void MapWithPerTenant(WebApplication app)
    {
        Map(app);
        app.MapGet("/per-tenant", static () => "per-tenant").AllowAnonymous().RequireRateLimiting(YafRateLimitPolicies.PerTenant);
    }

    private async Task<HttpTestHost> StartAsync((string Key, string Value)[] settings, IRateLimitStore? store = null)
    {
        var host = new HttpTestHost(
            settings.Any(static setting => setting.Key.StartsWith("RateLimiting:PerTenant:", StringComparison.Ordinal)) ? MapWithPerTenant : Map,
            collection =>
            {
                collection.AddYafApplication(static _ => { });
                if (store is not null)
                {
                    collection.AddSingleton(store);
                }
            },
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(settings.Select(static setting => KeyValuePair.Create<string, string?>(setting.Key, setting.Value)));
                builder.AddYafHttp(static http => http.AddRateLimiting());
            });
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }

    // A shared store as an app would register it: answers from a script and records each partition and limit it was asked about.
    private sealed class ScriptedStore(Func<string, int, RateLimitDecision> decide) : IRateLimitStore
    {
        private readonly ConcurrentQueue<(string Partition, int PermitsPerMinute)> _calls = new();

        public IReadOnlyList<(string Partition, int PermitsPerMinute)> Calls => [.. _calls];

        public ValueTask<RateLimitDecision> AcquireAsync(string partition, int permitsPerMinute, CancellationToken cancellationToken)
        {
            _calls.Enqueue((partition, permitsPerMinute));
            return ValueTask.FromResult(decide(partition, permitsPerMinute));
        }
    }
}
