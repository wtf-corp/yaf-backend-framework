using Microsoft.AspNetCore.Diagnostics.Buffering;
using Microsoft.AspNetCore.Diagnostics.Logging;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Buffering;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;

namespace YAF.Http.Logging;

/// <summary>Turns on YAF's HTTP logging, which is off by default (<c>12</c> §2 rule 9).</summary>
public static class YafHttpLoggingExtensions
{
    internal const HttpLoggingFields NeverLogged = HttpLoggingFields.RequestBody | HttpLoggingFields.ResponseBody | HttpLoggingFields.RequestQuery;

    private const string LogBufferingSection = "Telemetry:LogBuffering";

    /// <summary>
    /// Logs one record per request, after its response, with the method, the path, the status code, the duration and the allow-listed
    /// headers. <c>UseYafHttp</c> installs the middleware, before its other steps, so that a request it refuses is logged too.
    /// </summary>
    /// <remarks>
    /// What may reach the record is fixed, whatever the app configures in <see cref="HttpLoggingOptions"/> or
    /// <see cref="LoggingRedactionOptions"/>:
    /// <list type="bullet">
    /// <item>
    /// Request and response bodies are never logged, and the query string is dropped, also for an endpoint whose metadata
    /// (<see cref="HttpLoggingAttribute"/>) asks for them.
    /// </item>
    /// <item>
    /// Route parameters are redacted per <see cref="HttpRouteParameterRedactionMode.Strict"/>: each value goes through the redactor of its
    /// classification, and a parameter that is not classified is redacted as unknown. A parameter is classified in
    /// <see cref="LoggingRedactionOptions.RouteParameterDataClasses"/>, or with a classification attribute on a controller action's
    /// parameter; classify it <see cref="YAF.Core.Classification.YafTaxonomy.Public"/> to log it in clear. A request that matched no
    /// route is logged without its path.
    /// </item>
    /// <item>
    /// A header is logged only when it is allow-listed in <see cref="LoggingRedactionOptions.RequestHeadersDataClasses"/> or
    /// <see cref="LoggingRedactionOptions.ResponseHeadersDataClasses"/>, through the redactor of its classification. Both lists are empty
    /// by default.
    /// </item>
    /// </list>
    /// The redactors come from the host's <see cref="Microsoft.Extensions.Compliance.Redaction.IRedactorProvider"/>, YAF's redaction policy
    /// (<c>11</c> §3). Calling this again changes nothing.
    /// <para>
    /// It also binds <see cref="LogBufferingOptions"/> from the section <c>Telemetry:LogBuffering</c>, validated when the host starts. With
    /// <c>Telemetry:LogBuffering:Enabled</c>, the <c>Debug</c> and <c>Trace</c> records a request writes are held back, written when the
    /// request ends with a status of 500 or above, whatever caused it, and dropped otherwise (<c>12</c> §2 rule 8).
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// builder.AddYafHttpLogging();
    /// builder.Services.Configure&lt;LoggingRedactionOptions&gt;(options =>
    ///     options.RouteParameterDataClasses["sessionId"] = YafTaxonomy.Public);
    /// </code>
    /// </example>
    /// <param name="builder">The host builder of the service.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IHostApplicationBuilder AddYafHttpLogging(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (IsAdded(builder.Services))
        {
            return builder;
        }

        builder.Services.AddSingleton(new Added());
        builder.Services.AddHttpLoggingRedaction(static _ => { });
        builder.Services.PostConfigure<HttpLoggingOptions>(static options => options.LoggingFields &= ~NeverLogged);
        builder.Services.AddHttpLoggingInterceptor<NeverLoggedFieldsInterceptor>();
        builder.Services.PostConfigure<LoggingRedactionOptions>(static options =>
        {
            options.RequestPathParameterRedactionMode = HttpRouteParameterRedactionMode.Strict;
            options.IncludeUnmatchedRoutes = false;
        });
        AddLogBuffering(builder);
        return builder;
    }

    // Registers the per-request buffer, with no rule unless Telemetry:LogBuffering:Enabled: then a request's Debug and Trace records are held
    // back until LogBufferFlushMiddleware or YafExceptionHandler flushes them on a status of 500 or above, or dropped when the request ends
    // (12 §2 rule 8). Here and not in AddYafHttp, because the
    // buffer replaces the logger factory with the extended one, which changes the records of every host (each record with an exception
    // gains exception.type); a host of AddYafHttpLogging opts in to the package's logging.
    private static void AddLogBuffering(IHostApplicationBuilder builder)
    {
        builder.Services.AddYafOptions<LogBufferingOptions>(LogBufferingSection);
        builder.Logging.AddPerIncomingRequestBuffer(static _ => { });
        builder.Services.AddOptions<PerRequestLogBufferingOptions>().Configure<IOptions<LogBufferingOptions>>(static (buffering, options) =>
        {
            if (options.Value.Enabled)
            {
                buffering.Rules.Add(new LogBufferingFilterRule(logLevel: LogLevel.Debug));
            }
        });
    }

    internal static bool IsAdded(IServiceCollection services) => services.Any(static service => service.ServiceType == typeof(Added));

    internal static bool IsAdded(IServiceProvider services) => services.GetService(typeof(Added)) is not null;

    // Records that AddYafHttpLogging has run, so that a second call changes nothing and UseYafHttp installs the middleware.
    private sealed class Added;
}
