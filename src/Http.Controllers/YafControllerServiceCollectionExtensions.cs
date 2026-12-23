using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace YAF.Http.Controllers;

/// <summary>Sets up MVC controllers in a YAF service.</summary>
public static class YafControllerServiceCollectionExtensions
{
    /// <summary>
    /// Adds MVC controllers that read request JSON with the settings of minimal APIs, those of <c>AddYafHttp</c> among them: a member the
    /// target type does not have, a property given twice or nesting deeper than 32 levels is malformed, and a member of type
    /// <see cref="YAF.Core.Optional{T}"/> binds a JSON Merge Patch body. A body that cannot be bound is answered with the problem document
    /// of <see cref="HttpErrors.MalformedRequest"/>, as in minimal APIs. Calling it again changes nothing.
    /// </summary>
    /// <remarks>
    /// Call <c>AddYafHttp</c> too, and map the controllers after <c>UseYafHttp</c>. The settings are copied from the minimal API options
    /// when MVC's are first read, so the app's own changes to the minimal API options hold for both styles.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// builder.Services.AddYafControllers();
    /// var app = builder.Build();
    /// app.UseYafHttp();
    /// app.MapControllers();
    /// </code>
    /// </example>
    /// <param name="services">The services of the host.</param>
    /// <returns>The builder of the controllers, the same on a second call.</returns>
    public static IMvcBuilder AddYafControllers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(service => service.ServiceType == typeof(Registered))?.ImplementationInstance is Registered registered)
        {
            return registered.Builder;
        }

        var builder = services.AddControllers();
        services.AddSingleton(new Registered(builder));
        services.AddOptions<MvcJsonOptions>().Configure<IOptions<HttpJsonOptions>>(static (mvc, http) =>
        {
            var (from, to) = (http.Value.SerializerOptions, mvc.JsonSerializerOptions);
            to.PropertyNamingPolicy = from.PropertyNamingPolicy;
            to.UnmappedMemberHandling = from.UnmappedMemberHandling;
            to.AllowDuplicateProperties = from.AllowDuplicateProperties;
            to.MaxDepth = from.MaxDepth;
            to.TypeInfoResolver = from.TypeInfoResolver;
            foreach (var converter in from.Converters)
            {
                to.Converters.Add(converter);
            }
        });
        services.Configure<ApiBehaviorOptions>(static options => options.InvalidModelStateResponseFactory = static context =>
            new HttpResultActionResult(TypedResults.Problem(context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsMapper>()
                .Map([HttpErrors.MalformedRequest.ToError()], context.HttpContext))));
        return builder;
    }

    // Records that AddYafControllers has run, with the builder it returned.
    private sealed record Registered(IMvcBuilder Builder);
}
