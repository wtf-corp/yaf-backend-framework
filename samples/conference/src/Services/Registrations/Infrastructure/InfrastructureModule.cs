using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Infrastructure.Authorization;
using YAF.Samples.Conference.Registrations.Infrastructure.BackgroundWork;
using YAF.Samples.Conference.Registrations.Infrastructure.Messaging;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.ReadModels;
using YAF.Samples.Conference.Registrations.Infrastructure.Repositories;
using YAF.Samples.Conference.Registrations.Infrastructure.Sessions;

namespace YAF.Samples.Conference.Registrations.Infrastructure;

/// <summary>Adds the Registrations service's storage to a host.</summary>
public static class InfrastructureModule
{
    /// <summary>
    /// Adds <see cref="RegistrationsDbContext"/> on PostgreSQL over the connection string <c>ConnectionStrings:registrations</c> and the
    /// attendee repository, the attendee read model, the registration repository, the registration read model, the store of session summaries
    /// and their read model. Calling it again registers nothing.
    /// <para>
    /// It adds integration messaging with the outbox and the inbox in <see cref="RegistrationsDbContext"/>, and the events of
    /// <c>Conference.Contracts.Registrations</c>. The API does not start without <c>Messaging:App</c>, <c>Messaging:Service</c> and
    /// <c>Messaging:Transport</c>; the migrator needs none of them.
    /// </para>
    /// <para>
    /// It adds background work with the jobs and the state of process managers in <see cref="RegistrationsDbContext"/>: the API runs the job
    /// runners and the cron trigger, the migrator neither.
    /// </para>
    /// <para>
    /// In the Development environment only, it registers <see cref="DevelopmentPrivilegeSource"/>, which grants what the section
    /// <c>DevelopmentPrivileges</c> says and validates it at startup, unless the host registered an <see cref="IPrivilegeSource"/> first. Elsewhere the host must register its own.
    /// </para>
    /// </summary>
    /// <param name="builder">The host's builder. Its services must also hold the application layer and an execution context accessor.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static IHostApplicationBuilder AddRegistrationsInfrastructure(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddYafPostgres<RegistrationsDbContext>("registrations");
        builder.Services.TryAddScoped<IAttendeeRepository, AttendeeRepository>();
        builder.Services.TryAddScoped<IAttendeeReadModel, AttendeeReadModel>();
        builder.Services.TryAddScoped<IRegistrationRepository, RegistrationRepository>();
        builder.Services.TryAddScoped<IRegistrationReadModel, RegistrationReadModel>();
        builder.Services.TryAddScoped<ISessionSummaries, SessionSummaries>();
        builder.Services.TryAddScoped<ISessionSummaryReadModel, SessionSummaryReadModel>();
        builder.AddRegistrationsMessaging();
        builder.AddRegistrationsBackgroundWork();

        // A Development-only stand-in (ADR-0015): the Registrations service keeps no grants of its own.
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddYafOptions<DevelopmentPrivilegesOptions>(DevelopmentPrivilegesOptions.Section);
            builder.Services.TryAddSingleton<IPrivilegeSource, DevelopmentPrivilegeSource>();
        }

        return builder;
    }
}
