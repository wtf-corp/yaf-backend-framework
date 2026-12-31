using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Http.Collections;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;
using MvcJsonOptions = Microsoft.AspNetCore.Mvc.JsonOptions;

namespace YAF.Http.Controllers;

/// <summary>Sets up MVC controllers in a YAF service.</summary>
public static class YafControllerServiceCollectionExtensions
{
    /// <summary>
    /// Adds MVC controllers whose JSON takes these settings from the minimal API options, and no others: the naming policy, the handling of
    /// unmapped members and duplicate properties, the maximum depth, the type info resolver and the converters. With the values of
    /// <c>AddYafHttp</c>, a member the target type does not have, a property given twice or nesting deeper than 32 levels is malformed, and
    /// a member of type <see cref="YAF.Core.Optional{T}"/> binds a JSON Merge Patch body. A JSON body that cannot be bound is answered with
    /// the problem document of <see cref="HttpErrors.MalformedRequest"/>, code <c>core.request.malformed</c>. Each action takes its edge
    /// authorization from the marker of the request it dispatches, named with <see cref="DispatchesAttribute"/> or listed in the generated
    /// <see cref="Registration.IActionRequestRegistry"/> of its assembly; an action with neither is denied unless it declares its access by
    /// hand. Each action's endpoint describes the responses of the <c>Send</c> method it calls, with the value type of its request's result,
    /// as the typed results of a minimal API endpoint do, and a failure as the default response, a problem document. An action declared with
    /// <see cref="ListQueryAttribute"/> takes the accepted query as a parameter of type <see cref="ListQuery"/>. Calling it again changes
    /// nothing.
    /// </summary>
    /// <remarks>
    /// Call <c>AddYafHttp</c> too, and map the controllers after <c>UseYafHttp</c>. When MVC's options are first read, the naming policy,
    /// the handling of unmapped members and duplicate properties, the maximum depth, the type info resolver and the converters are copied
    /// from the minimal API options; other settings are not. A missing member binds as in minimal APIs: MVC infers no required member. The
    /// responses are read from the action's own code: an action that calls no <c>Send</c> method, or more than one, or calls it only from a
    /// lambda or a local function, describes none, and a status code or default response the action or its controller declares with
    /// <see cref="ProducesResponseTypeAttribute"/> or <see cref="ProducesDefaultResponseTypeAttribute"/> keeps that declaration.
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
    /// <exception cref="InvalidOperationException">
    /// When the actions are first read: an action dispatches a <see cref="YAF.Application.Authorization.SystemOnlyAttribute"/> request or one
    /// without exactly one authorization marker, or an assembly names a registry that is not an
    /// <see cref="Registration.IActionRequestRegistry"/> with a public parameterless constructor.
    /// </exception>
    public static IMvcBuilder AddYafControllers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.FirstOrDefault(service => service.ServiceType == typeof(Registered))?.ImplementationInstance is Registered registered)
        {
            return registered.Builder;
        }

        // No [Required] inferred from a non-nullable member: a missing member binds as in minimal APIs, and the validator decides.
        var builder = services.AddControllers(static options =>
        {
            options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            options.Conventions.Add(new DispatchedRequestConvention());
            options.Conventions.Add(new ResponseTypeConvention());

            // Special, the source of a CancellationToken: MVC neither infers the body for it nor lists it in the API description.
            options.ModelMetadataDetailsProviders.Add(new BindingSourceMetadataProvider(typeof(ListQuery), BindingSource.Special));
            options.ModelBinderProviders.Insert(0, new ListQueryModelBinder.Provider());
        });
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
