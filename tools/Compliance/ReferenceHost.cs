using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Http;
using YAF.Http.Logging;
using YAF.Infrastructure;
using YAF.Infrastructure.Idempotency;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Messaging.RabbitMq;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.PostgreSql;

namespace YAF.Compliance;

/// <summary>
/// A host that calls every YAF <c>Add*</c> an app calls, so that its <see cref="YafOptionsSection"/> registrations are the options of every
/// package (plan 0020, T50). The container is never built: the registrations are read from the service collection.
/// </summary>
internal static class ReferenceHost
{
    /// <summary>Gets the YAF assemblies whose <c>Add*</c> the host calls.</summary>
    internal static IReadOnlyList<Assembly> Assemblies { get; } =
    [
        typeof(YafApplicationServiceCollectionExtensions).Assembly,
        typeof(YafInfrastructureServiceCollectionExtensions).Assembly,
        typeof(YafDbContextServiceCollectionExtensions).Assembly,
        typeof(YafPostgresServiceCollectionExtensions).Assembly,
        typeof(YafHttpExtensions).Assembly,
        typeof(RabbitMqTransportOptions).Assembly,
    ];

    /// <summary>Registers every package and returns its options registrations, ordered by section.</summary>
    /// <returns>One <see cref="YafOptionsSection"/> per options class.</returns>
    internal static IReadOnlyList<YafOptionsSection> Sections() =>
        [
            .. Services()
                .Select(descriptor => descriptor.IsKeyedService ? null : descriptor.ImplementationInstance)
                .OfType<YafOptionsSection>()
                .OrderBy(section => section.Section, StringComparer.Ordinal),
        ];

    /// <summary>Registers every package, as an app does.</summary>
    /// <returns>The registrations; the container is never built.</returns>
    internal static IServiceCollection Services()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddYafApplication(static app => app.AddQuietHours());
        builder.Services.AddYafInfrastructure();
        builder.Services.AddYafOptions<MessagingOptions>("Messaging");
        builder.Services.AddYafOptions<OutboxOptions>("Outbox");
        builder.Services.AddYafOptions<InboxOptions>("Inbox");
        builder.Services.AddYafOptions<IdempotencyOptions>("Idempotency");
        builder.Services.AddYafOptions<RabbitMqTransportOptions>("Messaging:RabbitMq");
        builder.Services.AddYafOptions<JobsOptions>("Jobs");
        builder.Services.AddYafOptions<CronOptions>("Cron", reloadable: true);
        builder.AddYafPostgres<ReferenceDbContext>("reference");
        builder.AddYafHttp(static http => http.AddAuthentication().AddCors().AddRateLimiting());
        builder.AddYafHttpLogging();
        return builder.Services;
    }

    // The context AddYafPostgres needs a type for; it is never created. It opts in to the audit trail, so that the settings registered only
    // for an audit context are listed.
    private sealed class ReferenceDbContext(DbContextOptions<ReferenceDbContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext
    {
        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();
    }
}
