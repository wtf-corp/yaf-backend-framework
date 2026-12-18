using Microsoft.Extensions.Hosting;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Processes;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

namespace YAF.Samples.Conference.Registrations.Infrastructure.BackgroundWork;

/// <summary>Adds the Registrations service's background work to a host.</summary>
internal static class BackgroundWorkModule
{
    /// <summary>
    /// Adds the job runners and the cron trigger (07 §1, §3) with the jobs and the state of process managers in
    /// <see cref="RegistrationsDbContext"/> (04 §9), and the job handlers, cron jobs and process managers of the application layer. A migrator
    /// host runs no runner and no trigger.
    /// </summary>
    /// <param name="builder">The host's builder, to which <see cref="RegistrationsDbContext"/> has been added.</param>
    /// <returns><paramref name="builder"/>.</returns>
    internal static IHostApplicationBuilder AddRegistrationsBackgroundWork(this IHostApplicationBuilder builder) =>
        // A static class cannot be a type argument, so any type of the application assembly names it (plan 0013, deviation 21).
        builder.AddYafJobs(jobs => jobs
            .UseJobs<RegistrationsDbContext>()
            .UseProcessState<RegistrationsDbContext>()
            .AddHandlersFrom<RegisterAttendeeCommand>());
}
