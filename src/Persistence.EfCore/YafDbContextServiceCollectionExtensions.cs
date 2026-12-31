using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Infrastructure;
using YAF.Infrastructure.Health;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Conventions;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Health;
using YAF.Persistence.EfCore.Interceptors;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.Protection;
using YAF.Persistence.EfCore.Tenancy;
using YAF.Persistence.EfCore.UnitOfWork;

namespace YAF.Persistence.EfCore;

/// <summary>Registers a <see cref="YafDbContext"/> with YAF's conventions.</summary>
public static class YafDbContextServiceCollectionExtensions
{
    private const string PagingSection = "Paging";
    private const string PersistenceSection = "Persistence";
    private const string DisableRowLevelSecurityKey = "Persistence:DisableRowLevelSecurity";

    /// <summary>
    /// Registers <typeparamref name="TContext"/> per scope, with YAF's conventions, the interceptors that turn the removal of a
    /// soft-deletable row into an update, stamp the rows of a save, enforce their tenant and version the aggregate root rows, and the <see cref="IYafDbContextServices"/> it is created with. It also registers
    /// the <see cref="IUnitOfWork"/> and the <see cref="IQueryTransaction"/> of the scope over <typeparamref name="TContext"/>, unless they
    /// are registered already: the first context registered is the unit-of-work context. Calling it again for the same context registers nothing and does not run
    /// <paramref name="configure"/>.
    /// </summary>
    /// <typeparam name="TContext">The service's context.</typeparam>
    /// <param name="services">
    /// The application's services. Resolving the context needs an <see cref="IExecutionContextAccessor"/>: call
    /// <see cref="YAF.Application.YafApplicationServiceCollectionExtensions.AddYafApplication"/> first, or, in a design-time factory only,
    /// <see cref="YAF.Persistence.EfCore.Design.YafDesignTimeServiceCollectionExtensions.AddYafDesignTimeContext"/>. Resolving the
    /// <see cref="IUnitOfWork"/> also needs the aggregate tracker and the domain event publisher that <c>AddYafApplication</c> registers. The
    /// unit of work and the security event recorder log and count, so the host must register logging and metrics, as every .NET host builder
    /// does. A <see cref="TimeProvider"/> is added when none is registered.
    /// </param>
    /// <param name="configure">Chooses the database provider and its options.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>
    /// The model of the context fails to build, with an <see cref="InvalidOperationException"/> at its first use, when its
    /// <c>OnModelCreating</c> does not call <see cref="YafModelBuilderExtensions.ApplyYafModel"/> or a <see langword="string"/> property has
    /// no maximum length; the message names the property. A save throws <see cref="MissingExecutionContextException"/> when the scope has no
    /// execution context. An added tenant-owned row without a tenant gets the context's tenant; a save throws
    /// <see cref="InvalidOperationException"/>, naming the entity type, when an added, modified or deleted tenant-owned row belongs to another
    /// tenant or the context has no tenant. An added or modified aggregate root row gets a new version, which it keeps for the later saves of the
    /// same transaction; the update of a row is conditional on the version it was loaded with. In a context that implements
    /// <see cref="IAuditDbContext"/> the save also writes one row to <c>yaf_audit</c>, in its transaction, for each audited entity it adds,
    /// modifies or deletes.
    /// <para>
    /// One of the conventions it registers stores a member of an entity type marked <see cref="JsonColumnAttribute"/> as <c>jsonb</c>.
    /// </para>
    /// <para>
    /// The call throws <see cref="InvalidOperationException"/>, naming the context, when <typeparamref name="TContext"/> is already
    /// registered without it, for example by a plain <c>AddDbContext</c>: that registration would lack YAF's conventions, interceptors and
    /// model check. Register the context with this method alone.
    /// </para>
    /// <para>
    /// A service with several contexts keeps YAF's tables and its protected data in the unit-of-work context, the first one registered
    /// (<c>05</c> §5). The call throws <see cref="InvalidOperationException"/>, naming both contexts, when another context is registered
    /// already and <typeparamref name="TContext"/> implements <see cref="IAuditDbContext"/>, <see cref="ISecurityEventsDbContext"/>,
    /// <see cref="IBusinessEventsDbContext"/> or <see cref="ISubjectKeysDbContext"/>, or reaches a data class with protected fields: the
    /// services over those tables, the field protector and the subject keys are the host's, not bound per context. A further context with
    /// none of them is accepted.
    /// </para>
    /// <para>
    /// It registers <see cref="PagingOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Paging</c> of the host's configuration; a <c>Paging:MaxLimit</c> that is not a whole number of at least 1 fails startup.
    /// </para>
    /// <para>
    /// It registers <see cref="PersistenceOptions"/> the same way, from the section <c>Persistence</c>, and its switch
    /// <c>Persistence:DisableRowLevelSecurity</c> as an unsafe option with
    /// <see cref="YafApplicationServiceCollectionExtensions.AddYafUnsafeOption"/>: outside Development a host that turns it on without
    /// listing it in <c>Security:AcknowledgedUnsafe</c> does not start.
    /// </para>
    /// <para>
    /// For a context that implements <see cref="IAuditDbContext"/> it registers <see cref="AuditOptions"/> the same way, from the section
    /// <c>Audit</c>; an <c>Audit:SealLagThreshold</c> or <c>Audit:SealInterval</c> that is not a positive time span fails startup. For another
    /// context it registers no audit setting.
    /// </para>
    /// <para>
    /// It calls <see cref="YafInfrastructureServiceCollectionExtensions.AddYafInfrastructure"/>, so the service records security events to
    /// every registered sink as well.
    /// </para>
    /// <para>
    /// It registers a health check tagged <see cref="YafHealthTags.Ready"/> (timeout 2 s) that runs <c>SELECT 1</c> through a connection of
    /// <typeparamref name="TContext"/>, so as the role the service runs as. It is unhealthy while the database cannot be reached, and writes
    /// no description, exception or data.
    /// </para>
    /// <para>
    /// It registers a health check tagged <see cref="YafHealthTags.Startup"/> and <see cref="YafHealthTags.Ready"/> (timeout 2 s) that reads
    /// the migration history of <typeparamref name="TContext"/> through its connection, so as the role the service runs as, which needs
    /// <c>SELECT</c> on the history table. It is unhealthy while a migration of the context has not been applied, or the history cannot be
    /// read, and writes no description, exception or data.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafDbContext&lt;CatalogDbContext&gt;(options => options.UseNpgsql(connectionString));
    /// </code>
    /// </example>
    public static IServiceCollection AddYafDbContext<TContext>(this IServiceCollection services, Action<DbContextOptionsBuilder> configure)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(Registered<TContext>)))
        {
            return services;
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{typeof(TContext).FullName} is already registered without AddYafDbContext, so YAF's conventions, interceptors and model "
                + "check would not apply to it: register it with AddYafDbContext alone.");
        }

        var unitOfWorkContext = services.FirstOrDefault(descriptor => descriptor.ServiceType.IsGenericType
            && descriptor.ServiceType.GetGenericTypeDefinition() == typeof(Registered<>))?.ServiceType.GetGenericArguments()[0];
        services.AddSingleton(new Registered<TContext>());
        services.AddYafInfrastructure();
        services.TryAddScoped<IYafDbContextServices, YafDbContextServices>();
        services.TryAddScoped<IUnitOfWork, EfUnitOfWork<TContext>>();
        services.TryAddScoped<IQueryTransaction, EfQueryTransaction<TContext>>();
        services.AddYafOptions<PagingOptions>(PagingSection);
        services.AddYafOptions<PersistenceOptions>(PersistenceSection);
        services.AddYafUnsafeOption(
            DisableRowLevelSecurityKey,
            "Serves a database whose tenant-owned tables have no row-level security policy: the migrator warns about such a table instead of "
            + "refusing to finish, so only the query filters isolate its tenants.");
        services.AddHealthChecks().AddTypeActivatedCheck<DatabaseHealthCheck>(
            $"yaf.database.{typeof(TContext).Name}",
            failureStatus: null,
            tags: [YafHealthTags.Ready],
            timeout: TimeSpan.FromSeconds(2),
            typeof(TContext));
        services.AddHealthChecks().AddTypeActivatedCheck<PendingMigrationsHealthCheck>(
            $"yaf.migrations.{typeof(TContext).Name}",
            failureStatus: null,
            tags: [YafHealthTags.Startup, YafHealthTags.Ready],
            timeout: TimeSpan.FromSeconds(2),
            typeof(TContext));
        ProtectionRegistration.Add<TContext>(services, unitOfWorkContext);
        AuditRegistration.Add<TContext>(services, unitOfWorkContext);
        EventsRegistration.Add<TContext>(services, unitOfWorkContext);
        services.AddDbContext<TContext>((provider, options) =>
        {
            var yafServices = provider.GetRequiredService<IYafDbContextServices>();
            options.AddInterceptors(
                new SoftDeleteInterceptor(yafServices),
                new StampingInterceptor(yafServices),
                new TenantInterceptor(yafServices),
                new VersioningInterceptor());
            options.AddInterceptors(AuditRegistration.Interceptors<TContext>(yafServices));
            configure(options);
            ((IDbContextOptionsBuilderInfrastructure)options).AddOrUpdateExtension(new YafDbContextOptionsExtension());
        });
        return services;
    }

    // The refusal of a context with YAF's tables or protected data registered after the unit-of-work context (05 §5), naming both.
    internal static InvalidOperationException NotTheUnitOfWorkContext(Type context, string holds, Type unitOfWorkContext) =>
        new($"{context.FullName} {holds}, but {unitOfWorkContext.FullName} is registered before it and is the unit-of-work context: YAF's "
            + $"tables and protected data live in that one context. Move them to {unitOfWorkContext.Name}, or register {context.Name} first.");

    // Registered once per context type by AddYafDbContext; a registration of the context without it was made some other way.
    private sealed class Registered<TContext>;

    // The tenant scope is the one AddYafApplication registers, the last one as the container would resolve it; a host without it gets the
    // accessor's view, so that a context needs no registered ITenantScope.
    private sealed class YafDbContextServices(
        IExecutionContextAccessor executionContext,
        TimeProvider timeProvider,
        IEnumerable<ITenantScope> tenantScopes) : IYafDbContextServices
    {
        public IExecutionContextAccessor ExecutionContext { get; } = executionContext;

        public ITenantScope TenantScope { get; } = tenantScopes.LastOrDefault() ?? new AccessorTenantScope(executionContext);

        public TimeProvider TimeProvider { get; } = timeProvider;
    }

    // Reads the tenant and the additional tenants of the accessor's current context; no context, no tenant. Never cross-tenant.
    private sealed class AccessorTenantScope(IExecutionContextAccessor accessor) : ITenantScope
    {
        private static readonly IReadOnlySet<TenantId> s_noTenants = new HashSet<TenantId>().AsReadOnly();

        public TenantId? TenantId => Current?.TenantId;

        public IReadOnlySet<TenantId> AdditionalTenants => Current?.AdditionalTenants ?? s_noTenants;

        public bool IsCrossTenant => false;

        private IExecutionContext? Current
        {
            get
            {
                try
                {
                    return accessor.Current;
                }
                catch (MissingExecutionContextException)
                {
                    return null;
                }
            }
        }
    }
}
