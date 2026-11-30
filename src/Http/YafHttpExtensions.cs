using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace YAF.Http;

/// <summary>Sets up the HTTP side of a YAF service.</summary>
public static class YafHttpExtensions
{
    private const string HttpSection = "Http";

    private const string ProblemDetailsSection = "Http:ProblemDetails";

    /// <summary>
    /// Registers <see cref="IProblemDetailsMapper"/> and the exception handler that <see cref="UseYafHttp"/> installs, and binds
    /// <see cref="HttpOptions"/> from the section <c>Http</c> and <see cref="ProblemDetailsOptions"/> from <c>Http:ProblemDetails</c>.
    /// Calling it again changes nothing.
    /// </summary>
    /// <remarks>
    /// Both options are validated when the host starts: a <c>Http:ValidationStatusCode</c> other than 400 or 422, or a
    /// <c>Http:ProblemDetails:TypeBaseUri</c> that is not an absolute URI, fails startup with an
    /// <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> naming the key. A minimal API parameter that cannot be bound,
    /// a malformed JSON body among them, throws in every environment (<see cref="RouteHandlerOptions.ThrowOnBadRequest"/>), so that the
    /// exception handler answers it with <see cref="HttpErrors.MalformedRequest"/>.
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
        if (builder.Services.Any(service => service.ServiceType == typeof(IProblemDetailsMapper)))
        {
            return builder;
        }

        builder.Services.AddOptions<HttpOptions>()
            .Bind(builder.Configuration.GetSection(HttpSection))
            .Validate(options => options.ValidationStatusCode is 400 or 422, $"{HttpSection}:ValidationStatusCode must be 400 or 422.")
            .ValidateOnStart();
        builder.Services.AddOptions<ProblemDetailsOptions>()
            .Bind(builder.Configuration.GetSection(ProblemDetailsSection))
            .Validate(options => options.TypeBaseUri is { IsAbsoluteUri: true }, $"{ProblemDetailsSection}:TypeBaseUri must be an absolute URI.")
            .ValidateOnStart();
        builder.Services.AddSingleton<IProblemDetailsMapper, ProblemDetailsMapper>();
        builder.Services.AddExceptionHandler<YafExceptionHandler>();
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        return builder;
    }

    /// <summary>
    /// Installs YAF's HTTP pipeline. In this release that is the exception handler: an exception that escapes an endpoint becomes a problem
    /// document, <see cref="HttpErrors.MalformedRequest"/> for a request that could not be read and <see cref="HttpErrors.Unhandled"/> with
    /// the generic detail for anything else, which is logged once, with the trace id, and by nothing else.
    /// </summary>
    /// <remarks>
    /// Call <see cref="AddYafHttp"/> first, and call this once, on the service's <c>WebApplication</c> (an <see cref="IApplicationBuilder"/>)
    /// before mapping endpoints, so that it encloses them. A request the client cancelled closes with 499 and no error log.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafHttp();
    /// var app = builder.Build();
    /// app.UseYafHttp();
    /// app.MapEndpoints&lt;Program&gt;();
    /// app.Run();
    /// </code>
    /// </example>
    /// <param name="app">The application builder of the service.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IApplicationBuilder UseYafHttp(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        // The middleware requires a fallback handler; YafExceptionHandler answers every exception, so the fallback never runs.
        app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = static _ => Task.CompletedTask });
        return app;
    }
}
