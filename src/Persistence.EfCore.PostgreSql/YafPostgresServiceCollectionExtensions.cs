using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using YAF.Application.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Persistence.EfCore.PostgreSql.Idempotency;
using YAF.Persistence.EfCore.PostgreSql.Jobs;
using YAF.Persistence.EfCore.PostgreSql.Messaging;
using YAF.Persistence.EfCore.PostgreSql.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Processes;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Persistence.EfCore.PostgreSql.Workers;
using YAF.Persistence.EfCore.Processes;

namespace YAF.Persistence.EfCore.PostgreSql;

/// <summary>Connects a <see cref="YafDbContext"/> to PostgreSQL.</summary>
public static class YafPostgresServiceCollectionExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TContext"/> with <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> on
    /// PostgreSQL over the connection string <c>ConnectionStrings:&lt;connectionName&gt;</c>: retry on transient failures, a command
    /// timeout of 30 seconds, PostgreSQL's error detail only in Development, and snake_case names for tables and columns, also the columns
    /// of complex types (<c>price_amount</c>). EF Core's migration history table is <c>__ef_migrations_history</c>, with no schema. The
    /// transaction-local settings <c>yaf.tenant_ids</c> and <c>yaf.bypass_rls</c> that row-level security reads go with the first reader
    /// command of a transaction, unless the transaction has them already: in front of a query's own text, and before a save, which always
    /// runs in a transaction, as a command of their own. A command of a migration is left as it is. Calling it again for the same context
    /// registers nothing.
    /// <para>
    /// It also registers the <see cref="IDatabaseMigrator{TContext}"/> that <see cref="MigratorWorker{TDbContext}"/> runs. It connects with
    /// <c>ConnectionStrings:&lt;connectionName&gt;-migrator</c>, whose role owns the schema, with the model and conventions of the context
    /// and without its interceptors. It creates the database when it is missing, through the maintenance database <c>postgres</c> with the
    /// same credentials, which needs <c>CREATEDB</c> on that role, and migrates under a session advisory lock keyed by the database and
    /// context names, so that migrators started together apply each migration once. Then it grants the role named by
    /// <c>Postgres:Roles:&lt;connectionName&gt;:Runtime</c> <c>USAGE</c> on the model's schemas and <c>SELECT, INSERT, UPDATE, DELETE</c> on
    /// their tables, and the same as default privileges for the tables its role creates there later. When
    /// <c>Postgres:Roles:&lt;connectionName&gt;:Maintenance</c> names a role, it grants that role <c>CONNECT</c>, <c>USAGE</c> on the schemas
    /// and <c>EXECUTE</c> on the partition functions <c>yaf_create_month</c> and <c>yaf_drop_month</c>, and nothing else; without that key it
    /// grants the maintenance role nothing. It creates no role.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IAuditDbContext"/> it also registers the scoped <see cref="IAuditRowSource"/>, which reads
    /// the rows below its snapshot's <c>xmin</c> under <c>pg_try_advisory_xact_lock</c>, in the order of their transaction ids, and the
    /// singleton <see cref="IPartitionMaintenance"/>, which drops an expired month of the audit trail after its checkpoints on
    /// <c>ConnectionStrings:&lt;connectionName&gt;-maintenance</c>. That connection string is checked at its first call, not at startup.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IOutboxDbContext"/> it also registers the scoped <see cref="IOutboxClaims"/>, unless one is
    /// registered already: one <c>UPDATE</c> in a transaction of its own that locks its candidate rows with <c>FOR UPDATE SKIP LOCKED</c> in
    /// the order of their ids and takes at most the first open row of each partition key. It also registers the hosted listener that wakes the
    /// outbox relay when another instance commits a row: on <c>ConnectionStrings:&lt;connectionName&gt;-direct</c>, a connection that
    /// bypasses any transaction-mode pooler, it sends <c>LISTEN yaf_outbox</c> and wakes the relay on each notification. Without that
    /// connection string the relay polls every <c>Outbox:PollInterval</c>. Log event <c>OutboxWakeUpMode</c> says at start which mode is
    /// active. The listener does not run in a migrator host. When that connection string is set when this method is called, it also replaces
    /// the <see cref="IOutboxSignal"/>, whichever of this method and <c>AddYafMessaging</c> is called first: after a commit that wrote an
    /// outbox row it wakes the local relay at once and sends <c>NOTIFY yaf_outbox</c> in the background on a short-lived connection from
    /// the direct connection string, one for the commits made while one is being sent. A notification that fails is dropped and fails no
    /// command; the other instances find the rows at their next poll. A host has one outbox context, the one
    /// <see cref="YafMessagingPersistenceExtensions.UseOutbox{TContext}"/> names: the call throws <see cref="InvalidOperationException"/>,
    /// naming both contexts, when another context that implements <see cref="IOutboxDbContext"/> is registered with this method already,
    /// and registers nothing for the second one.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IJobsDbContext"/> it also registers the scoped <see cref="IJobStatements"/>, unless one is
    /// registered already: a job's row is inserted with <c>INSERT … ON CONFLICT DO NOTHING</c> in the transaction open on the context, so a
    /// second schedule with the deduplication key of a pending or running job writes nothing and raises no error. It also registers the hosted
    /// listener that wakes the job runners when another instance commits a job: on <c>ConnectionStrings:&lt;connectionName&gt;-direct</c>
    /// only, it sends <c>LISTEN yaf_jobs</c> and wakes the runners on each notification. Without that connection string the runners poll every
    /// <c>Jobs:PollInterval</c>. Log event <c>JobsWakeUpMode</c> says at start which mode is active. The listener does not run in a migrator
    /// host nor in a host without a job store. When that connection string is set when this method is called, it also replaces the
    /// <see cref="YAF.Infrastructure.Jobs.IJobSignal"/>, whichever of this method and <c>AddYafJobs</c> is called first: after a commit that
    /// scheduled a job it wakes the local runners at once and sends <c>NOTIFY yaf_jobs</c> in the background, as the outbox's notifier does.
    /// The first context that implements <see cref="IJobsDbContext"/> registered with this method wins: the statements, the listener and the
    /// notifier are those of its connection, and a later jobs context registers none of them. Register the unit-of-work context, which
    /// <see cref="YafJobsPersistenceExtensions.UseJobs{TContext}"/> names, first.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IProcessDbContext"/> it also registers the scoped <see cref="IProcessStateLocks"/>, unless one
    /// is registered already: a process is created with <c>INSERT … ON CONFLICT DO NOTHING</c> and read with <c>SELECT … FOR UPDATE</c> in the
    /// unit of work's transaction, so the messages of one process are handled one after the other.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IIdempotencyDbContext"/> it also registers the scoped <see cref="IIdempotencyStatements"/>,
    /// unless one is registered already: the lock of a tenant's key is <c>pg_try_advisory_xact_lock(int, int)</c> in the unit of work's
    /// transaction, which does not wait, so a second request with a key in progress is told so at once.
    /// </para>
    /// <para>
    /// When <c>ConnectionStrings:&lt;connectionName&gt;-direct</c> is set when this method is called, it also registers the host's
    /// <see cref="YAF.Infrastructure.Workers.IDistributedLock"/> for singleton workers: a session advisory lock on an unpooled connection of
    /// its own from that connection string, never on the main one, held until the handle is disposed or the connection breaks. It takes the
    /// place of the lease lock, whichever of this method and <c>AddYafLeaseLock</c> is called first, and leaves a lock the app registered
    /// itself. Without that connection string, a context that implements <see cref="IAuditDbContext"/> and
    /// <see cref="YAF.Persistence.EfCore.Workers.ILeasesDbContext"/> gets the lease lock (<c>AddYafLeaseLock</c>) with its audit trail, and
    /// any other host with a singleton worker calls <c>AddYafLeaseLock</c>. Log event <c>SingletonLockMode</c> says at start which mode is
    /// active.
    /// </para>
    /// </summary>
    /// <typeparam name="TContext">The service's context.</typeparam>
    /// <param name="builder">The host builder of the service. Its services must also hold an
    /// <see cref="YAF.Application.Context.IExecutionContextAccessor"/> and a <see cref="TimeProvider"/>.</param>
    /// <param name="connectionName">The name of the connection string.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <remarks>
    /// When the host starts it fails with an <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> naming the key if the
    /// connection string is missing or, outside Development, does not set <c>SSL Mode=VerifyFull</c>; the same holds for
    /// <c>ConnectionStrings:&lt;connectionName&gt;-direct</c> when it is set. Development allows any SSL mode.
    /// <para>
    /// The call throws <see cref="InvalidOperationException"/>, naming the context, when <typeparamref name="TContext"/> is already
    /// registered without it, by <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> or a plain
    /// <c>AddDbContext</c>. It registers nothing in that case, not the check of the connection string either, because a context
    /// configured some other way need not use it. Register the context with this method alone.
    /// </para>
    /// <para>
    /// The migrator throws <see cref="InvalidOperationException"/> naming the key when the migrator's connection string or the runtime
    /// role's key is missing, or when, outside Development, the migrator's connection string does not set <c>SSL Mode=VerifyFull</c>; it
    /// checks before it connects, and Development allows any SSL mode there too. It throws naming
    /// <c>Postgres:Roles:&lt;connectionName&gt;:Maintenance</c> when that role does not exist, is a superuser, has <c>BYPASSRLS</c>, owns a
    /// table or has a privilege on a table of the model. It throws
    /// naming the database and <c>CREATEDB</c> when the database is missing and its role may not create it. A service that does not migrate
    /// needs no migrator connection string: nothing checks it at startup. With
    /// <see cref="PersistenceOptions.DisableRowLevelSecurity"/> on, the migrator logs a warning naming a tenant-owned table without
    /// row-level security instead of failing on it.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// var builder = WebApplication.CreateBuilder(args);
    /// builder.AddYafPostgres&lt;CatalogDbContext&gt;("catalog");
    /// </code>
    /// </example>
    public static IHostApplicationBuilder AddYafPostgres<TContext>(this IHostApplicationBuilder builder, string connectionName)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(Registered<TContext>)))
        {
            return builder;
        }

        if (builder.Services.Any(descriptor => descriptor.ServiceType == typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{typeof(TContext).FullName} is already registered without AddYafPostgres, so its connection string would not be checked "
                + "at startup: register it with AddYafPostgres alone.");
        }

        if (typeof(IOutboxDbContext).IsAssignableFrom(typeof(TContext))
            && builder.Services.FirstOrDefault(IsOutboxContext) is { } outbox)
        {
            throw new InvalidOperationException(
                $"{typeof(TContext).FullName} implements IOutboxDbContext, but {outbox.ServiceType.GetGenericArguments()[0].FullName} is "
                + "registered with AddYafPostgres as an outbox context already: a host has one outbox, in the context UseOutbox names.");
        }

        builder.Services.AddSingleton(new Registered<TContext>());
        var configuration = builder.Configuration;
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddSingleton<IDatabaseMigrator<TContext>>(services => new PostgresDatabaseMigrator<TContext>(
            services.GetRequiredService<IServiceScopeFactory>(),
            configuration.GetConnectionString($"{connectionName}-migrator"),
            configuration[$"Postgres:Roles:{connectionName}:Runtime"],
            configuration[$"Postgres:Roles:{connectionName}:Maintenance"],
            services.GetRequiredService<TimeProvider>(),
            connectionName,
            development,
            services.GetRequiredService<IOptions<PersistenceOptions>>().Value.DisableRowLevelSecurity,
            services.GetRequiredService<ILogger<PostgresDatabaseMigrator<TContext>>>()));
        var key = $"ConnectionStrings:{connectionName}";
        builder.Services.AddOptions<PostgresConnectionCheck>(typeof(TContext).FullName)
            .Validate(_ => configuration.GetConnectionString(connectionName) is { Length: > 0 }, $"{key} is missing.")
            .Validate(
                _ => development || configuration.GetConnectionString(connectionName) is not { Length: > 0 } connectionString
                    || new NpgsqlConnectionStringBuilder(connectionString).SslMode == SslMode.VerifyFull,
                $"{key} must set SSL Mode=VerifyFull outside Development.")
            .Validate(
                _ => development || configuration.GetConnectionString($"{connectionName}-direct") is not { Length: > 0 } direct
                    || new NpgsqlConnectionStringBuilder(direct).SslMode == SslMode.VerifyFull,
                $"{key}-direct must set SSL Mode=VerifyFull outside Development.")
            .ValidateOnStart();
        builder.Services.AddYafDbContext<TContext>(options =>
        {
            var connection = new NpgsqlConnectionStringBuilder(
                configuration.GetConnectionString(connectionName) ?? throw new InvalidOperationException($"{key} is missing."))
            {
                IncludeErrorDetail = development,
            };
            options.UseNpgsql(
                connection.ConnectionString,
                npgsql => npgsql.EnableRetryOnFailure().CommandTimeout(30).MigrationsHistoryTable("__ef_migrations_history"));
            options.AddInterceptors(new TransactionScopeInterceptor());
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new PostgresOptionsExtension());
        });
        if (typeof(IAuditDbContext).IsAssignableFrom(typeof(TContext)))
        {
            builder.Services.AddScoped<IAuditRowSource>(services => new CommitSafeAuditRowSource(services.GetRequiredService<TContext>()));
            builder.Services.AddSingleton<IPartitionMaintenance>(services => new PartitionMaintenance<TContext>(
                services.GetRequiredService<IServiceScopeFactory>(),
                configuration.GetConnectionString($"{connectionName}-maintenance"),
                $"ConnectionStrings:{connectionName}-maintenance",
                development,
                services.GetRequiredService<ILogger<PartitionMaintenance<TContext>>>()));
        }

        if (typeof(IOutboxDbContext).IsAssignableFrom(typeof(TContext)))
        {
            builder.Services.TryAddScoped<IOutboxClaims>(services => new SkipLockedOutboxClaims(
                services.GetRequiredService<TContext>(), services.GetRequiredService<TimeProvider>()));

            // The descriptors are read when the container is built, so a migrator worker added after this call is seen.
            var descriptors = builder.Services;
            builder.Services.AddHostedService(services => new OutboxListener(
                services, connectionName, configuration.GetConnectionString($"{connectionName}-direct"), descriptors.Any(IsMigratorWorker)));

            // Replace, not TryAdd: the messaging registration adds IOutboxSignal with TryAdd, so the notifier wins in either call order.
            if (configuration.GetConnectionString($"{connectionName}-direct") is { Length: > 0 } direct)
            {
                builder.Services.Replace(ServiceDescriptor.Singleton<IOutboxSignal>(services => new OutboxNotifier(
                    services.GetKeyedService<IOutboxSignal>(OutboxServiceKeys.LocalSignal), direct)));
            }
        }

        if (typeof(IJobsDbContext).IsAssignableFrom(typeof(TContext)))
        {
            builder.Services.TryAddScoped<IJobStatements>(services => new PostgresJobStatements(services.GetRequiredService<TContext>()));
            var services = builder.Services;
            JobsWakeUp.Add(services, configuration, connectionName, () => services.Any(IsMigratorWorker));
        }

        if (typeof(IProcessDbContext).IsAssignableFrom(typeof(TContext)))
        {
            builder.Services.TryAddScoped<IProcessStateLocks>(services => new ForUpdateProcessLocks(services.GetRequiredService<TContext>()));
        }

        if (typeof(IIdempotencyDbContext).IsAssignableFrom(typeof(TContext)))
        {
            builder.Services.TryAddScoped<IIdempotencyStatements>(services => new PostgresIdempotencyStatements(
                services.GetRequiredService<TContext>()));
        }

        DistributedLockSelection.Add(builder.Services, configuration, connectionName);
        return builder;
    }

    private static bool IsOutboxContext(ServiceDescriptor descriptor) =>
        descriptor.ServiceType is { IsGenericType: true } type
        && type.GetGenericTypeDefinition() == typeof(Registered<>)
        && typeof(IOutboxDbContext).IsAssignableFrom(type.GetGenericArguments()[0]);

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MigratorWorker<>);

    // Registered once per context type by AddYafPostgres; a registration of the context without it was made some other way.
    private sealed class Registered<TContext>;

    // The options type the startup check of the connection string is registered under; it holds nothing.
    private sealed class PostgresConnectionCheck;
}
