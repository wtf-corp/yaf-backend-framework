using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;

namespace YAF.Samples.Conference.Registrations.Application;

/// <summary>Adds the Registrations service's use cases to a host.</summary>
public static class ApplicationModule
{
    /// <summary>
    /// Adds the application layer with the handlers and validators of this assembly, from its generated registry, its capability catalogue
    /// and the default pipeline.
    /// </summary>
    /// <param name="builder">The host's builder.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static IHostApplicationBuilder AddRegistrationsApplication(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // A static class cannot be a type argument, so any type of this assembly names it (plan 0013, deviation 21).
        builder.Services.AddYafApplication(app => app
            .AddHandlersFrom<RegisterAttendeeCommand>()
            .AddCapabilities<Capabilities>()
            .UsePipeline(pipeline => pipeline.UseDefaults()));
        return builder;
    }
}
