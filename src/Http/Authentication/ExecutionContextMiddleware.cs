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
/// <c>acr</c>, or a service), the tenant is the one <see cref="TenantResolution"/> finds, there is no initiator, the correlation id is new
/// and the origin is <c>http</c>. A token without a subject is answered with <see cref="AuthorizationErrors.Unauthenticated"/>, and a tenant
/// that is refused with the error of the refusal; the request then goes no further.
/// </summary>
/// <remarks>One instance per scope. The context ends when the rest of the pipeline has run.</remarks>
internal sealed class ExecutionContextMiddleware(
    PrincipalFactory principals,
    TenantResolution tenants,
    IExecutionContextScopeFactory scopes) : IMiddleware
{
    private const string Origin = "http";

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

        using (scopes.Begin(new ExecutionContextSeed(tenant.Value, actor, Initiator: null, CorrelationId.New(), Origin)))
        {
            await next(context).ConfigureAwait(false);
        }
    }
}
