using System.Diagnostics;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Http.Authentication;

/// <summary>
/// Begins the execution context of each request, after authentication and before authorization (<c>04</c> §7, HTTP row; <c>08</c> §1): the
/// actor is the caller that <see cref="PrincipalFactory"/> makes of the authenticated user (anonymous, a user with its <c>amr</c> and
/// <c>acr</c>, or a service), the tenant is the one <see cref="TenantResolution"/> finds, there is no initiator, the correlation id is the
/// one in the W3C <c>baggage</c> entry <c>yaf.correlation_id</c> when that is a valid id and a new one otherwise (<c>12</c> §1), and the
/// origin is <c>http</c>. The idempotency key is the <c>Idempotency-Key</c> header of a <c>POST</c>, taken as sent: its format is checked after
/// authorization (<c>08</c> §1, deviation 5), and an empty header gives no key. A token without a subject is answered with <see cref="AuthorizationErrors.Unauthenticated"/>, and a tenant that
/// is refused with the error of the refusal; the request then goes no further.
/// </summary>
/// <remarks>One instance per scope. The context ends when the rest of the pipeline has run.</remarks>
internal sealed class ExecutionContextMiddleware(
    PrincipalFactory principals,
    TenantResolution tenants,
    IExecutionContextScopeFactory scopes) : IMiddleware
{
    private const string Origin = "http";

    private const string BaggageHeader = "baggage";

    private const string CorrelationKey = "yaf.correlation_id";

    private const string IdempotencyKeyHeader = "Idempotency-Key";

    // Parses the header as W3C baggage, whatever propagator the app has set as the current one.
    private static readonly DistributedContextPropagator s_baggage = DistributedContextPropagator.CreateW3CPropagator();

    /// <summary>
    /// Registers the middleware, <see cref="PrincipalFactory"/> (which asks an <see cref="IUserIdResolver"/> the app registered),
    /// <see cref="TenantResolution"/>, the authorization services that <c>UseYafHttp</c> installs after it, with
    /// <see cref="AuthorizationResultHandler"/>, and <see cref="BearerEvents"/> as the events of every bearer scheme. Calling it again changes
    /// nothing.
    /// </summary>
    public static void Register(IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(ExecutionContextMiddleware)))
        {
            return;
        }

        services.AddSingleton<PrincipalFactory>();
        TenantResolution.Register(builder);
        services.AddAuthorization();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, AuthorizationResultHandler>();
        services.AddScoped<BearerEvents>();
        services.ConfigureAll<JwtBearerOptions>(options => options.EventsType = typeof(BearerEvents));
        services.AddScoped<ExecutionContextMiddleware>();
    }

    /// <inheritdoc/>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var ct = context.RequestAborted;
        if (await principals.CreateAsync(context.User, ct).ConfigureAwait(false) is not { } actor)
        {
            Result refused = AuthorizationErrors.Unauthenticated;
            await HttpResultMapper.ToResponse(refused, context).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        var tenant = await tenants.ResolveAsync(context, actor, ct).ConfigureAwait(false);
        if (tenant.IsFailure)
        {
            await HttpResultMapper.ToResponse(tenant, context).ExecuteAsync(context).ConfigureAwait(false);
            return;
        }

        var seed = new ExecutionContextSeed(tenant.Value, actor, Initiator: null, CorrelationFrom(context.Request), Origin)
        {
            IdempotencyKey = IdempotencyKeyFrom(context.Request),
        };
        using (scopes.Begin(seed))
        {
            await next(context).ConfigureAwait(false);
        }
    }

    // 08 §3 Idempotency: read on POST only. Several values are joined as the header reads; the check after authorization refuses them.
    private static string? IdempotencyKeyFrom(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
        {
            return null;
        }

        string? key = request.Headers[IdempotencyKeyHeader];
        return string.IsNullOrEmpty(key) ? null : key;
    }

    // The incoming id is used only when it is a guid in the form CorrelationId writes (format D) and not empty; anything else gets a new
    // id. Other baggage entries are not read.
    private static CorrelationId CorrelationFrom(HttpRequest request)
    {
        string? header = request.Headers[BaggageHeader];
        if (string.IsNullOrEmpty(header))
        {
            return CorrelationId.New();
        }

        var entries = s_baggage.ExtractBaggage(header, static (carrier, field, out value, out values) =>
        {
            value = field == BaggageHeader ? (string?)carrier : null;
            values = null;
        });
        var incoming = entries?.FirstOrDefault(static entry => entry.Key == CorrelationKey).Value;
        return Guid.TryParseExact(incoming, "D", out var id) && id != Guid.Empty ? CorrelationId.From(id) : CorrelationId.New();
    }
}
