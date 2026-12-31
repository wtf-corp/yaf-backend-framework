using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Domain;
using YAF.Http.Authentication;
using YAF.Http.Authorization;
using YAF.Http.Collections;
using YAF.Http.Concurrency;
using YAF.Http.Cors;
using YAF.Http.Headers;
using YAF.Http.Idempotency;
using YAF.Http.Json;
using YAF.Http.Limits;
using YAF.Http.Logging;
using YAF.Http.Pipeline;
using YAF.Http.RateLimiting;
using YAF.Http.Tracing;

namespace YAF.Http;

/// <summary>Sets up the HTTP side of a YAF service.</summary>
public static class YafHttpExtensions
{
    private const string HttpSection = "Http";

    private const string ProblemDetailsSection = "Http:ProblemDetails";

    /// <summary>
    /// Registers <see cref="IProblemDetailsMapper"/> and the exception handler that <see cref="UseYafHttp"/> installs, binds
    /// <see cref="HttpOptions"/> from the section <c>Http</c> and <see cref="ProblemDetailsOptions"/> from <c>Http:ProblemDetails</c>, and
    /// sets the JSON of minimal API requests and responses: camelCase property names, enums as their names, and smart enumerations as their
    /// <see cref="Enumeration{TSelf}.Code"/> through <see cref="EnumerationJsonConverterFactory"/>. A request body is read strictly: a member
    /// the target type does not have, a property given twice or nesting deeper than 32 levels is a malformed request. A member of type
    /// <see cref="YAF.Core.Optional{T}"/> binds a JSON Merge Patch body, of <c>application/merge-patch+json</c> or <c>application/json</c>: a
    /// missing member is not supplied, <see langword="null"/> is a supplied <see langword="null"/>, and a written optional is its value, or
    /// left out when not supplied. An
    /// <see cref="IProblemDetailsMapper"/> the app registered before the call is kept, and the rest is registered all the same. Calling it
    /// again changes nothing.
    /// </summary>
    /// <remarks>
    /// Both options are validated when the host starts: a <c>Http:ValidationStatusCode</c> other than 400 or 422, or a
    /// <c>Http:ProblemDetails:TypeBaseUri</c> that is not an absolute URI, or an entry of <c>Http:TrustedProxies</c> that is not an IP address
    /// or of <c>Http:TrustedNetworks</c> that is not a network in CIDR notation, fails startup with an
    /// <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> naming the key. A minimal API parameter that cannot be bound,
    /// a malformed JSON body among them, throws in every environment (<see cref="RouteHandlerOptions.ThrowOnBadRequest"/>), so that the
    /// exception handler answers it with <see cref="HttpErrors.MalformedRequest"/>. Of the strict settings only the depth of 32 also applies
    /// when a response is written (<see cref="JsonSerializerOptions.MaxDepth"/>).
    /// <para>
    /// No log record holds a request's path or query string (<c>12</c> §2), whatever the app's logging rules say: ASP.NET Core's hosting
    /// records <c>Request starting</c> and <c>Request finished</c> and the routing matcher's debug records are not written, and the scope
    /// that hosting opens for each request keeps its <c>RequestId</c> without its <c>RequestPath</c>. Hosting's warnings and errors are
    /// still written. An app that registers its own <see cref="IExternalScopeProvider"/> keeps it, and with it the path in that scope.
    /// </para>
    /// <para>
    /// Kestrel sends no <c>Server</c> header (<c>08</c> §6). A request body is limited to <c>Http:MaxRequestBodyBytes</c> and a request's
    /// time to <c>Http:RequestTimeout</c> (<see cref="HttpOptions"/>); an endpoint's own <c>[RequestSizeLimit]</c> or <c>[RequestTimeout]</c> wins.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafHttp();
    /// </code>
    /// </example>
    /// <param name="builder">The host builder of the service.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IHostApplicationBuilder AddYafHttp(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(service => service.ServiceType == typeof(Registered)))
        {
            return builder;
        }

        builder.Services.AddSingleton(new Registered());
        builder.Services.AddSingleton<PipelineRecord>();
        builder.Services.AddTransient<IStartupFilter, PipelineStartupFilter>();
        builder.Services.AddYafOptions<HttpOptions>(HttpSection)
            .Validate(options => options.ValidationStatusCode is 400 or 422, $"{HttpSection}:ValidationStatusCode must be 400 or 422.")
            .Validate(static options => options.TrustedProxies.All(ForwardedHeadersSetup.IsAddress),
                $"{HttpSection}:TrustedProxies must hold IP addresses, such as 10.0.0.5.")
            .Validate(static options => options.TrustedNetworks.All(ForwardedHeadersSetup.IsNetwork),
                $"{HttpSection}:TrustedNetworks must hold networks in CIDR notation, such as 10.0.0.0/8.");
        builder.Services.AddYafOptions<ProblemDetailsOptions>(ProblemDetailsSection)
            .Validate(options => options.TypeBaseUri is { IsAbsoluteUri: true }, $"{ProblemDetailsSection}:TypeBaseUri must be an absolute URI.");
        builder.Services.TryAddSingleton<IProblemDetailsMapper, ProblemDetailsMapper>();
        builder.Services.AddExceptionHandler<YafExceptionHandler>();
        builder.Services.TryAddSingleton<IExternalScopeProvider, RequestPathFreeScopeProvider>();
        builder.Services.AddSingleton<IPostConfigureOptions<LoggerFilterOptions>, HostingLogFilters>();
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        builder.Services.Configure<KestrelServerOptions>(static options => options.AddServerHeader = false);
        builder.Services.AddRequestTimeouts();
        builder.Services.AddOptions<RequestTimeoutOptions>().Configure<IOptions<HttpOptions>>(static (timeouts, http) =>
            timeouts.DefaultPolicy = new RequestTimeoutPolicy { Timeout = http.Value.RequestTimeout, TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable });
        builder.Services.ConfigureHttpJsonOptions(static options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
            options.SerializerOptions.AllowDuplicateProperties = false;
            options.SerializerOptions.MaxDepth = 32;
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
            options.SerializerOptions.Converters.Add(new EnumerationJsonConverterFactory());
            options.SerializerOptions.Converters.Add(new OptionalJsonConverterFactory());
            options.SerializerOptions.TypeInfoResolver = (options.SerializerOptions.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver())
                .WithAddedModifier(OptionalJsonConverterFactory.SkipUnsupplied);
        });
        return builder;
    }

    /// <summary>
    /// Sets up the HTTP side of a YAF service as <see cref="AddYafHttp(IHostApplicationBuilder)"/> does, then adds the optional parts that
    /// <paramref name="configure"/> asks for on the <see cref="YafHttpBuilder"/>, such as authentication.
    /// </summary>
    /// <remarks>
    /// Each part can be added once; asking for it again changes nothing. A part's options are validated when the host starts, as those of
    /// <see cref="AddYafHttp(IHostApplicationBuilder)"/> are.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// </code>
    /// </example>
    /// <param name="builder">The host builder of the service.</param>
    /// <param name="configure">Adds the optional parts.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IHostApplicationBuilder AddYafHttp(this IHostApplicationBuilder builder, Action<YafHttpBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        builder.AddYafHttp();
        configure(new YafHttpBuilder(builder));
        if (builder.Services.Any(service => service.ImplementationType == typeof(JwtBearerSetup)))
        {
            ExecutionContextMiddleware.Register(builder);
            builder.Services.TryAddEnumerable(ServiceDescriptor.Scoped<IAuthorizationHandler, PermissionHandler>());

            // 08 §2, S1: an endpoint that declares nothing needs an authenticated caller and is then denied. ASP.NET Core combines the
            // fallback with the requirements of an IAuthorizationRequirementData such as RequirePermissionAttribute, so the fallback lets
            // such an endpoint through to its own requirements, and only those.
            builder.Services.Configure<AuthorizationOptions>(static options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireAssertion(static context => context.Resource is HttpContext http
                    && http.GetEndpoint()?.Metadata.GetMetadata<IAuthorizationRequirementData>() is not null)
                .Build());
        }

        return builder;
    }

    /// <summary>
    /// Installs YAF's HTTP pipeline. In this release that is the exception handler: an exception that escapes an endpoint becomes a problem
    /// document, <see cref="HttpErrors.MalformedRequest"/> for a request that could not be read and <see cref="HttpErrors.Unhandled"/> with
    /// the generic detail for anything else, which is logged once, with the trace id, and by nothing else.
    /// </summary>
    /// <remarks>
    /// Call <see cref="AddYafHttp(IHostApplicationBuilder, Action{YafHttpBuilder})"/> with <see cref="YafHttpBuilder.AddAuthentication"/> first,
    /// register the app's <see cref="YAF.Application.Authorization.IPrivilegeSource"/>, and call this once, on the service's <c>WebApplication</c>
    /// (an <see cref="IApplicationBuilder"/>) before mapping endpoints, so that it encloses them. A request the client cancelled closes with
    /// 499 and no error log.
    /// <para>
    /// The pipeline is built by this method only. The host does not start, with an <see cref="InvalidOperationException"/> whose message
    /// names each fault, when <see cref="AddYafHttp(IHostApplicationBuilder)"/> ran and this method did not, when this method was called more
    /// than once, or when the app called the platform's <c>UseAuthentication</c> or <c>UseAuthorization</c> before it.
    /// </para>
    /// <para>
    /// When <see cref="YafHttpLoggingExtensions.AddYafHttpLogging"/> has run, HTTP logging comes first, so that every response is logged, and
    /// a step inside the exception handler writes the request's held-back log records when it ends with a status of 500 or above.
    /// Next come the forwarded headers: <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> set the client's address and the scheme only
    /// on a request from <see cref="HttpOptions.TrustedProxies"/> or <see cref="HttpOptions.TrustedNetworks"/>; with both empty, the default,
    /// they are taken from no sender, loopback included. After the exception handler, outside Development only, an HTTPS response carries
    /// <c>Strict-Transport-Security: max-age=31536000; includeSubDomains</c>, except for <c>localhost</c>, <c>127.0.0.1</c> and <c>[::1]</c>,
    /// and an HTTP request is redirected to HTTPS with <c>307</c>, to the port the platform finds (<c>HTTPS_PORT</c> or the server's HTTPS
    /// address); with no such port it is not redirected. The exception handler comes before this step (<c>08</c> §1), so a problem document
    /// answered from an exception, a <c>500</c> or a <c>400</c>, has no <c>Strict-Transport-Security</c>. A browser that has noted the
    /// policy from an earlier response keeps it until its max-age (RFC 6797 §8.6). Then come the security headers of <see cref="SecurityHeadersOptions"/>, written on every response, problem
    /// documents included: <c>X-Content-Type-Options: nosniff</c>, <c>Content-Security-Policy</c>, <c>Referrer-Policy</c> and
    /// <c>Permissions-Policy</c>, and <c>Cache-Control: no-store</c>, or <c>private, no-cache</c> on a response with an <c>ETag</c>; a
    /// response that set its own <c>Cache-Control</c> keeps it. Then, when the request has an <see cref="System.Diagnostics.Activity"/> of
    /// the W3C format, every response carries <c>traceresponse</c>, in the format of <c>traceparent</c>: <c>00-</c>, the trace id, the span
    /// id and the flags of that activity, which continues an incoming <c>traceparent</c>; no other correlation header is written. Then come
    /// the request limits: a body larger than
    /// <see cref="HttpOptions.MaxRequestBodyBytes"/> is <see cref="HttpErrors.MalformedRequest"/>, and a request that runs past
    /// <see cref="HttpOptions.RequestTimeout"/> is cancelled and answered with <c>503</c> and <c>core.request.timeout</c>, without an error
    /// log. When <see cref="YafHttpBuilder.AddCors"/> has run, CORS comes next: a preflight from an origin of
    /// <see cref="YafCorsOptions.AllowedOrigins"/> is answered there, before authentication. Then it installs authentication, the request's execution context,
    /// the rate limiter when <see cref="YafHttpBuilder.AddRateLimiting"/> has run, and authorization, in this order. The context's actor is the authenticated caller (anonymous, a user with the token's <c>amr</c> and <c>acr</c>, or a service), its tenant
    /// the one that <see cref="TenantResolutionOptions"/> names, its correlation id new and its origin <c>http</c>. A token without a subject
    /// is answered with <c>401</c>, and a tenant that is malformed, differs from the address or holds no grant of the caller with its problem
    /// document. These steps run after routing, which a <c>WebApplication</c> puts first, so that the tenant is checked against the selected
    /// endpoint.
    /// </para>
    /// <para>
    /// Authorization then denies by default: an endpoint with <see cref="Authorization.RequirePermissionAttribute"/> needs that permission
    /// in the request's tenant, and an endpoint that declares no authorization at all needs an authenticated caller and is then refused
    /// with <c>403</c>. An anonymous caller is challenged with <c>401</c>. Last, before the endpoint binds its parameters, a <c>PUT</c>,
    /// <c>PATCH</c> or <c>DELETE</c> of an endpoint that dispatches a request marked
    /// <see cref="YAF.Application.Pipeline.RequiresIfMatchAttribute"/>, or of any endpoint that dispatches a request when
    /// <see cref="HttpOptions.RequireIfMatch"/> is on, is refused without <c>If-Match</c> with <see cref="HttpErrors.IfMatchRequired"/>, and
    /// with a value that is not one quoted strong tag (<see cref="IfMatch"/>) with <see cref="HttpErrors.MalformedRequest"/>. Then a
    /// <c>POST</c> whose <c>Idempotency-Key</c> is not one value of 1 to 128 visible ASCII characters is refused with
    /// <see cref="HttpErrors.MalformedIdempotencyKey"/>. The execution context took the key as sent; only a request marked
    /// <see cref="YAF.Application.Pipeline.IdempotentAttribute"/> uses it. Last, on an endpoint declared with
    /// <see cref="ListQueryAttribute"/>, a query name the list does not accept is refused with <see cref="HttpErrors.UnknownQueryParameter"/>,
    /// a sort field it does not declare with <see cref="HttpErrors.UnknownSortField"/>, and a <c>limit</c> that is not a number, or
    /// a filter or <c>after</c> given more than once, with <see cref="HttpErrors.MalformedRequest"/>; the endpoint binds the rest as
    /// <see cref="ListQuery"/>.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// builder.Services.AddSingleton&lt;IPrivilegeSource, AppPrivilegeSource&gt;();
    /// var app = builder.Build();
    /// app.UseYafHttp();
    /// app.MapEndpoints&lt;Program&gt;();
    /// app.Run();
    /// </code>
    /// </example>
    /// <param name="app">The application builder of the service.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">Authentication was not added, no <see cref="YAF.Application.Authorization.IPrivilegeSource"/>
    /// is registered, or <c>Auth:ApiKey:Enabled</c> is <see langword="true"/> and no <see cref="IApiKeyStore"/> or no
    /// <see cref="YAF.Application.Security.Protection.IKeyRing"/> is registered (<c>09</c> §3); the message names each one that is missing.
    /// Or <c>Auth:Jwt:Authority</c>, <c>Auth:Jwt:Audiences</c>, <c>Auth:Jwt:Providers</c>, <c>Authentication:Schemes:Bearer:SigningKeys</c>
    /// or <c>Auth:ApiKey:Enabled</c> changed after
    /// <see cref="YafHttpBuilder.AddAuthentication"/> read them to choose the schemes; the message names the key. The service does not start.</exception>
    public static IApplicationBuilder UseYafHttp(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        RequiredExtensionPoints.Check(app.ApplicationServices);
        var record = app.ApplicationServices.GetRequiredService<PipelineRecord>();
        if (!record.Begin(app))
        {
            return app;
        }

        var logging = YafHttpLoggingExtensions.IsAdded(app.ApplicationServices);
        if (logging)
        {
            app.UseHttpLogging();
            record.Add("HttpLogging");
        }

        ForwardedHeadersSetup.Use(app);
        record.Add("ForwardedHeaders");

        // The middleware requires a fallback handler; YafExceptionHandler answers every exception, so the fallback never runs.
        app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = static _ => Task.CompletedTask });
        record.Add("ExceptionHandler");
        if (logging)
        {
            app.UseMiddleware<LogBufferFlushMiddleware>();
            record.Add("LogBufferFlush");
        }

        TransportSecuritySetup.Use(app);
        record.Add("TransportSecurity");
        app.UseMiddleware<SecurityHeadersMiddleware>();
        record.Add("SecurityHeaders");
        app.UseMiddleware<TraceResponseMiddleware>();
        record.Add("TraceResponse");
        app.UseRequestTimeouts();
        record.Add("RequestTimeouts");
        app.UseMiddleware<RequestLimitsMiddleware>();
        record.Add("RequestLimits");
        CorsSetup.Use(app);
        record.Add("Cors");

        app.UseAuthentication();
        record.Add("Authentication");
        app.UseMiddleware<ExecutionContextMiddleware>();
        record.Add("ExecutionContext");
        RateLimitingSetup.Use(app);
        record.Add("RateLimiter");
        app.UseAuthorization();
        record.Add("Authorization");
        app.UseMiddleware<IfMatchRequiredMiddleware>();
        record.Add("IfMatchRequired");
        app.UseMiddleware<IdempotencyKeyCheckMiddleware>();
        record.Add("IdempotencyKeyCheck");
        app.UseMiddleware<ListQueryMiddleware>();
        record.Add("ListQueryCheck");
        return app;
    }

    // Records that AddYafHttp has run, so that a second call changes nothing while an app's own mapper, registered first, does not stop it.
    private sealed class Registered;
}
