using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

namespace YAF.Samples.Conference.Catalog.Application;

/// <summary>Adds the Catalog service's use cases to a host.</summary>
public static class ApplicationModule
{
    /// <summary>
    /// Adds the application layer with the handlers and validators of this assembly, from its generated registry, its capability catalogue
    /// and the default pipeline, and the quiet hours that the session reminders keep, from the section <c>QuietHours</c>.
    /// </summary>
    /// <param name="builder">The host's builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    #region add-application
    public static IHostApplicationBuilder AddCatalogApplication(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // A static class cannot be a type argument, so any type of this assembly names it (plan 0013, deviation 21).
        builder.Services.AddYafApplication(app => app
            .AddHandlersFrom<CreateSessionCommand>()
            .AddCapabilities<Capabilities>()
            .UsePipeline(pipeline => pipeline.UseDefaults())
            .AddQuietHours());
        return builder;
    }
    #endregion
}
