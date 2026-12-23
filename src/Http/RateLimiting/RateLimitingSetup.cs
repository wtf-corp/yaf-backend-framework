using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Context;

namespace YAF.Http.RateLimiting;

// 08 §6 rows Rate limit and Rejection, with the platform's limiter (ASP.NET Core 11.0.1, research §4). The global limiter partitions an
// authenticated caller by its kind and id, from the execution context that runs before it, and an anonymous one by its client address; the
// named policy yaf.per-tenant partitions by the context's tenant. An endpoint with DisableRateLimiting skips both. Each partition asks the
// IRateLimitStore, in memory per instance unless the app registers its own.
internal static class RateLimitingSetup
{
    private const string Section = "RateLimiting";

    private const string PerTenantKey = $"{Section}:PerTenant:PermitsPerMinute";

    // The partition of requests without a remote address, or without a tenant for the tenant policy: one shared bucket, so that a missing
    // value is no way around the limit (plan 0038, decision log).
    private const string None = "none";

    public static void Register(IHostApplicationBuilder builder)
    {
        if (builder.Services.Any(static service => service.ServiceType == typeof(Added)))
        {
            return;
        }

        builder.Services.AddSingleton(new Added());
        builder.Services.AddYafOptions<RateLimitingOptions>(Section, reloadable: true)
            .Validate(static options => options.PerPrincipal.PermitsPerMinute is not null, $"{Section}:PerPrincipal:PermitsPerMinute must be set.")
            .Validate(static options => options.PerAddress.PermitsPerMinute is not null, $"{Section}:PerAddress:PermitsPerMinute must be set.");
        builder.Services.TryAddSingleton<IRateLimitStore, InMemoryRateLimitStore>();
        builder.Services.AddRateLimiter();
        // 10 §1 rule 6: the limits are reloadable. Each request reads the current ones, and a partition's key holds its limit, so that a
        // changed limit starts a new bucket. The policy per tenant exists when its limit is set at startup, which the startup check relies
        // on; a reload that unsets it keeps the limit read at startup instead of leaving those endpoints unlimited.
        builder.Services.AddOptions<RateLimiterOptions>().Configure<IOptionsMonitor<RateLimitingOptions>, IRateLimitStore>(static (limiter, monitor, store) =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = RejectAsync;
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => Caller(context) is { } principal
                ? Partition(store, $"principal:{principal}", monitor.CurrentValue.PerPrincipal.PermitsPerMinute!.Value)
                : Partition(store, $"address:{context.Connection.RemoteIpAddress?.ToString() ?? None}", monitor.CurrentValue.PerAddress.PermitsPerMinute!.Value));
            if (monitor.CurrentValue.PerTenant.PermitsPerMinute is { } atStartup)
            {
                limiter.AddPolicy(YafRateLimitPolicies.PerTenant, context =>
                    Partition(store, $"tenant:{Current(context).TenantId?.ToString() ?? None}", monitor.CurrentValue.PerTenant.PermitsPerMinute ?? atStartup));
            }
        });
        builder.Services.AddTransient<IStartupFilter, PerTenantCheck>();
    }

    // Without AddRateLimiting no limiter is installed.
    public static void Use(IApplicationBuilder app)
    {
        if (app.ApplicationServices.GetService(typeof(Added)) is not null)
        {
            app.UseRateLimiter();
        }
    }

    private static IExecutionContext Current(HttpContext context) =>
        context.RequestServices.GetRequiredService<IExecutionContextAccessor>().Current;

    // The kind and id of an authenticated caller; null for an anonymous one.
    private static string? Caller(HttpContext context) => Current(context).Actor switch
    {
        { Kind: PrincipalKind.Anonymous } => null,
        { UserId: { } id } actor => $"{actor.Kind}:{id}",
        var actor => $"{actor.Kind}:{actor.Name}",
    };

    // The partition's limiter, which asks the store with the current limit. The platform keys it by partition and limit, so that a changed
    // limit gets a limiter of its own; the store keys its counters the same way.
    private static RateLimitPartition<string> Partition(IRateLimitStore store, string key, int permits) =>
        RateLimitPartition.Get($"{key}:{permits}", _ => new StoreRateLimiter(store, key, permits));

    // 08 §6 row Rejection: 429 with Retry-After in whole seconds from the lease, and the problem document of HttpErrors.RateLimited.
    private static async ValueTask RejectAsync(OnRejectedContext rejected, CancellationToken ct)
    {
        var context = rejected.HttpContext;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        var mapper = context.RequestServices.GetRequiredService<IProblemDetailsMapper>();
        await TypedResults.Problem(mapper.Map([HttpErrors.RateLimited.ToError()], context)).ExecuteAsync(context).ConfigureAwait(false);
    }

    // Records that AddRateLimiting has run, so that a second call changes nothing and UseYafHttp installs the limiter.
    private sealed class Added;

    // 08 §6 row Rate limit, per tenant: off until configured. An endpoint that asks for the policy while it is off fails the start, instead of
    // going unlimited or failing its requests. The filter runs when the host starts, after the app has mapped its endpoints.
    private sealed class PerTenantCheck(IOptions<RateLimitingOptions> options, EndpointDataSource endpoints) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            if (options.Value.PerTenant.PermitsPerMinute is not null)
            {
                return;
            }

            var naming = endpoints.Endpoints
                .Where(static endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == YafRateLimitPolicies.PerTenant)
                .Select(static endpoint => endpoint.DisplayName)
                .ToList();
            if (naming.Count > 0)
            {
                throw new InvalidOperationException(
                    $"The endpoints {string.Join(", ", naming)} ask for the rate limit policy {YafRateLimitPolicies.PerTenant}, which is off: set {PerTenantKey}.");
            }
        };
    }
}

// The generated validator that AddYafOptions requires: each limit set is at least 1. That the limits per principal and per address are set
// is the hand-written check in RateLimitingSetup.Register.
[OptionsValidator]
internal sealed partial class RateLimitingOptionsValidator : IValidateOptions<RateLimitingOptions>;
