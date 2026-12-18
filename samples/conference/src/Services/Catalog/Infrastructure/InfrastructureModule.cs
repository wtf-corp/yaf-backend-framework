using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging;
using YAF.Messaging.RabbitMq;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;
using YAF.Samples.Conference.Catalog.Infrastructure.Authorization;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.ReadModels;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.Repositories;
using YAF.Samples.Conference.Catalog.Infrastructure.Reminders;
using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Catalog.Infrastructure;

/// <summary>Adds the Catalog service's storage to a host.</summary>
public static class InfrastructureModule
{
    /// <summary>
    /// Adds <see cref="CatalogDbContext"/> on PostgreSQL over the connection string <c>ConnectionStrings:catalog</c>, the session repository
    /// and the session read model. Calling it again registers nothing.
    /// <para>
    /// It also registers the catalog's database migrator, which the worker of <c>Catalog.Migrator</c> runs: it connects with
    /// <c>ConnectionStrings:catalog-migrator</c> and grants the role named by <c>Postgres:Roles:catalog:Runtime</c>. The API reads neither key.
    /// </para>
    /// <para>
    /// It adds integration messaging with the outbox and the inbox in <see cref="CatalogDbContext"/>: the event types of <c>Conference.Contracts.Catalog</c>,
    /// the integration event handlers of the application layer and the transport that <c>Messaging:Transport</c> names: <c>InMemory</c>, which
    /// the Development settings choose for a service run on its own, or <c>RabbitMq</c>, on the broker of <c>ConnectionStrings:rabbit</c>. The
    /// API does not start without <c>Messaging:App</c>, <c>Messaging:Service</c> and <c>Messaging:Transport</c>; the migrator needs none of them.
    /// </para>
    /// <para>
    /// It adds background work with its jobs and cron occurrences in <see cref="CatalogDbContext"/> and the job handlers of the application
    /// layer: the API runs a job runner for each queue and the cron trigger, the migrator runs neither. The session reminders write a log
    /// line, the sample's stand-in for a channel, unless the host registered an <see cref="ISessionReminders"/> first.
    /// </para>
    /// <para>
    /// In the Development environment only, it registers <see cref="DevelopmentPrivilegeSource"/>, which grants what the section
    /// <c>DevelopmentPrivileges</c> says and validates it at startup, unless the host registered an <see cref="IPrivilegeSource"/> first. Elsewhere the host must register its own.
    /// </para>
    /// </summary>
    /// <param name="builder">The host's builder. Its services must also hold the application layer and an execution context accessor.</param>
    /// <returns><paramref name="builder"/>.</returns>
    public static IHostApplicationBuilder AddCatalogInfrastructure(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        #region registration
        builder.AddYafPostgres<CatalogDbContext>("catalog");
        builder.Services.TryAddScoped<ISessionRepository, SessionRepository>();
        builder.Services.TryAddScoped<ISessionReadModel, SessionReadModel>();
        #endregion

        // A static class cannot be a type argument, so any type of the application assembly names it (plan 0013, deviation 21).
        builder.AddYafMessaging(messaging => messaging
            .UseOutbox<CatalogDbContext>()
            .UseInbox<CatalogDbContext>()
            .PublishEventsFrom(typeof(SessionPublishedV1).Assembly)
            .AddHandlersFrom<CreateSessionCommand>()
            .AddRabbitMq()
            .UseTransportFromConfiguration());

        builder.AddYafJobs(jobs => jobs
            .UseJobs<CatalogDbContext>()
            .AddHandlersFrom<CreateSessionCommand>());
        builder.Services.TryAddSingleton<ISessionReminders, LoggingSessionReminders>();

        // A Development-only stand-in (ADR-0015): the Catalog service keeps no grants of its own.
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddYafOptions<DevelopmentPrivilegesOptions>(DevelopmentPrivilegesOptions.Section);
            builder.Services.TryAddSingleton<IPrivilegeSource, DevelopmentPrivilegeSource>();
        }

        return builder;
    }
}
