using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Http;
using YAF.Http.RateLimiting;
using YAF.Testing;

namespace Http.Tests.RateLimiting;

// 08 §6 rows Rate limit and Rejection; 09 §2 API4, API6. The limiters replenish on the platform's own clock, which takes no TimeProvider
// (System.Threading.RateLimiting 11.0.1), so each test sets a limit per minute and spends it at once (plan 0038, risks).
public sealed class RateLimitingTests : IAsyncDisposable
{
    private const string TenantA = "0193a5a0-0000-7000-8000-0000000000b1";

    private const string TenantB = "0193a5a0-0000-7000-8000-0000000000b2";

    private readonly List<HttpTestHost> _hosts = [];

    [Fact]
    public async Task OverThePrincipalsLimit_Is429WithRetryAfterAndAProblem()
    {
        var host = await StartAsync([("RateLimiting:PerPrincipal:PermitsPerMinute", "2")]);
        var token = host.Issuer!.CreateToken();

        using var first = await SendAsync(host, "/open", token: token);
        using var second = await SendAsync(host, "/open", token: token);
        using var third = await SendAsync(host, "/open", token: token);

        (first.StatusCode, second.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK));
        third.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        third.Headers.RetryAfter!.Delta.Should().BeGreaterThan(TimeSpan.Zero);
        third.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        (await ProblemAsync(third)).GetProperty("code").GetString().Should().Be("core.request.rate_limited");
    }

    [Fact]
    public async Task AnonymousCallers_AreLimitedPerAddress()
    {
        var host = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1"), ("Http:TrustedProxies:0", "127.0.0.1")]);

        using var first = await SendAsync(host, "/open", address: "203.0.113.7");
        using var again = await SendAsync(host, "/open", address: "203.0.113.7");
        using var other = await SendAsync(host, "/open", address: "203.0.113.8");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        other.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TwoPrincipals_HaveTheirOwnBuckets()
    {
        var host = await StartAsync([("RateLimiting:PerPrincipal:PermitsPerMinute", "1")]);
        var first = host.Issuer!.CreateToken();
        var second = host.Issuer.CreateToken(static descriptor => descriptor.Claims["sub"] = "user-0002");

        using var once = await SendAsync(host, "/open", token: first);
        using var again = await SendAsync(host, "/open", token: first);
        using var other = await SendAsync(host, "/open", token: second);

        once.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        other.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ThePerTenantPolicy_LimitsOneTenant()
    {
        var host = await StartAsync([("RateLimiting:PerTenant:PermitsPerMinute", "1")], perTenantEndpoint: true);

        using var once = await SendAsync(host, "/per-tenant", tenant: TenantA);
        using var again = await SendAsync(host, "/per-tenant", tenant: TenantA);
        using var other = await SendAsync(host, "/per-tenant", tenant: TenantB);

        once.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await ProblemAsync(again)).GetProperty("code").GetString().Should().Be("core.request.rate_limited");
        other.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S3")]
    public async Task NamingThePerTenantPolicyWithoutItsSetting_FailsTheStart()
    {
        var start = () => StartAsync([], perTenantEndpoint: true);

        (await start.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain(YafRateLimitPolicies.PerTenant).And.Contain("RateLimiting:PerTenant:PermitsPerMinute");
    }

    [Fact]
    public async Task AddRateLimiting_PermitsAboveTheCap_FailsTheStart()
    {
        // Far above the cap the token bucket's replenishment period rounds to zero, which it refuses on the first request (plan 0041, research §2).
        var start = () => StartAsync([("RateLimiting:PerPrincipal:PermitsPerMinute", "2000000000")]);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Failures.Should().ContainSingle().Which.Should().StartWith("RateLimiting:").And.Contain("PerPrincipal.PermitsPerMinute");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1000001")]
    public async Task AddRateLimiting_PermitsJustOutsideTheRange_FailsTheStart(string permits)
    {
        var start = () => StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", permits)]);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Failures.Should().ContainSingle().Which.Should().StartWith("RateLimiting:").And.Contain("PerAddress.PermitsPerMinute");
    }

    [Theory]
    [InlineData("RateLimiting:PerPrincipal:PermitsPerMinute")]
    [InlineData("RateLimiting:PerAddress:PermitsPerMinute")]
    public async Task AddRateLimiting_ARequiredLimitUnset_FailsTheStart(string key)
    {
        var start = () => StartAsync([(key, "")]);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Failures.Should().ContainSingle().Which.Should().StartWith(key);
    }

    [Fact]
    public async Task AddRateLimiting_PermitsAtTheCap_Starts()
    {
        var host = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1000000")]);

        using var response = await SendAsync(host, "/open");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DisableRateLimiting_SkipsTheGlobalLimiter()
    {
        var host = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1")]);

        using var first = await SendAsync(host, "/unlimited");
        using var second = await SendAsync(host, "/unlimited");
        using var limited = await SendAsync(host, "/open");
        using var refused = await SendAsync(host, "/open");

        (first.StatusCode, second.StatusCode, limited.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK));
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task TheLimiter_RunsAfterTheExecutionContext()
    {
        // The execution context refuses a malformed tenant before the limiter counts the request, so the principal's one permit is left.
        var host = await StartAsync([("RateLimiting:PerPrincipal:PermitsPerMinute", "1")]);
        var token = host.Issuer!.CreateToken();

        using var first = await SendAsync(host, "/open", token: token, tenant: "tenant-1");
        using var second = await SendAsync(host, "/open", token: token, tenant: "tenant-1");
        using var counted = await SendAsync(host, "/open", token: token);

        (first.StatusCode, second.StatusCode).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        (await ProblemAsync(second)).GetProperty("code").GetString().Should().Be("core.tenant.malformed");
        counted.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AddRateLimiting_IsIdempotent()
    {
        var host = await StartAsync(
            [("RateLimiting:PerTenant:PermitsPerMinute", "1")], perTenantEndpoint: true, configure: static http => http.AddRateLimiting().AddRateLimiting());

        using var once = await SendAsync(host, "/per-tenant", tenant: TenantA);
        using var again = await SendAsync(host, "/per-tenant", tenant: TenantA);

        once.StatusCode.Should().Be(HttpStatusCode.OK);
        again.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        host.Services.GetServices<YafOptionsSection>().Should()
            .ContainSingle(static section => section.OptionsType == typeof(RateLimitingOptions))
            .Which.Should().Be(new YafOptionsSection(typeof(RateLimitingOptions), "RateLimiting", Reloadable: true));
    }

    [Fact]
    public async Task AReloadedLimit_TakesEffect()
    {
        // 10 §1 rule 6: rate limits are reloadable. A changed limit applies to a partition that already spent its permits.
        var host = await StartAsync([("RateLimiting:PerAddress:PermitsPerMinute", "1")]);
        using var first = await SendAsync(host, "/open");
        using var refused = await SendAsync(host, "/open");
        var configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
        configuration["RateLimiting:PerAddress:PermitsPerMinute"] = "3";

        configuration.Reload();
        using var afterReload = await SendAsync(host, "/open");

        (first.StatusCode, refused.StatusCode).Should().Be((HttpStatusCode.OK, HttpStatusCode.TooManyRequests));
        afterReload.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S2")]
    public async Task RequestsWithoutARemoteAddress_ShareOnePartition()
    {
        // Fail closed: a request whose address is unknown is not a way around the limit (plan 0038, decision log).
        var host = await StartAsync(
            [("RateLimiting:PerAddress:PermitsPerMinute", "1")], services: static services => services.AddSingleton<IStartupFilter>(new NoRemoteAddress()));

        using var first = await SendAsync(host, "/open");
        using var second = await SendAsync(host, "/open");

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpTestHost host, string path, string? token = null, string? address = null, string? tenant = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (address is not null)
        {
            request.Headers.Add("X-Forwarded-For", address);
        }

        if (tenant is not null)
        {
            request.Headers.Add("X-Tenant-Id", tenant);
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);

    // Anonymous endpoints: these tests check the limiter, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        app.MapGet("/open", static () => "open").AllowAnonymous();
        app.MapGet("/unlimited", static () => "unlimited").AllowAnonymous().DisableRateLimiting();
    }

    private static void MapWithPerTenant(WebApplication app)
    {
        Map(app);
        app.MapGet("/per-tenant", static () => "per-tenant").AllowAnonymous().RequireRateLimiting(YafRateLimitPolicies.PerTenant);
    }

    private async Task<HttpTestHost> StartAsync(
        (string Key, string Value)[] settings,
        bool perTenantEndpoint = false,
        Action<YafHttpBuilder>? configure = null,
        Action<IServiceCollection>? services = null)
    {
        var host = new HttpTestHost(
            perTenantEndpoint ? MapWithPerTenant : Map,
            collection =>
            {
                collection.AddYafApplication(static _ => { });
                services?.Invoke(collection);
            },
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(settings.Select(static setting => KeyValuePair.Create<string, string?>(setting.Key, setting.Value)));
                builder.AddYafHttp(configure ?? (static http => http.AddRateLimiting()));
            });
        _hosts.Add(host);
        await host.StartAsync().ConfigureAwait(true);
        return host;
    }

    // Takes the client's address off every request before the pipeline sees it, as a transport that reports none would.
    private sealed class NoRemoteAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(static (context, following) =>
            {
                context.Connection.RemoteIpAddress = null;
                return following(context);
            });
            next(app);
        };
    }
}
