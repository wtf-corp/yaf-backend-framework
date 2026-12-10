using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Repositories;

namespace YAF.Samples.Conference.Registrations.Infrastructure;

/// <summary>Adds the Registrations service's storage to a host.</summary>
public static class InfrastructureModule
{
    /// <summary>
    /// Adds <see cref="RegistrationsDbContext"/> on PostgreSQL over the connection string <c>ConnectionStrings:registrations</c> and the
    /// attendee repository. Calling it again registers nothing.
    /// </summary>
    /// <param name="builder">The host's builder. Its services must also hold the application layer and an execution context accessor.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static IHostApplicationBuilder AddRegistrationsInfrastructure(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddYafPostgres<RegistrationsDbContext>("registrations");
        builder.Services.TryAddScoped<IAttendeeRepository, AttendeeRepository>();
        return builder;
    }
}
