using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.Enrichment;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.BusinessEvents;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Idempotency;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;

namespace YAF.Application;

/// <summary>Adds the YAF application layer to a service collection.</summary>
public static class YafApplicationServiceCollectionExtensions
{
    private const string PrivilegeCacheSection = "Authorization:PrivilegeCache";
    private const string StepUpSection = "Auth:StepUp";
    private const string PipelineSection = "Yaf:Pipeline";
    private const string SecuritySection = "Security";

    /// <summary>
    /// Adds the application layer: the dispatcher, the aggregate tracker and the domain event publisher (each per scope), the handlers of the assemblies the builder
    /// names, the pipeline order, the error catalogue of the loaded services (<see cref="IErrorCatalogProvider"/>) and startup checks that stop the host when
    /// a request type has no handler or more than one, when a process manager is listed and no <c>IProcessRouter</c> is registered (call
    /// <c>AddYafJobs</c>), when two errors of the catalogue share a code, when a declared request has a
    /// <see cref="MarkupAttribute"/> member, as no markup sanitizer exists yet, and when a declared request is marked
    /// <see cref="IdempotentAttribute"/> and no <see cref="IIdempotencyStore"/> is registered (call <c>AddYafIdempotency</c>), is also marked
    /// <see cref="NoTransactionAttribute"/>, or has a result type with a member classified personal, sensitive personal or secret while no
    /// <c>IKeyRing</c> is registered (call <c>AddYafEncryption</c>): such a result is stored encrypted, and the key ring of purpose
    /// <c>idempotency</c> is required at start. It registers the runner that, before any hosted service starts,
    /// validates the options registered through <c>AddYafOptions</c> and runs every <see cref="IStartupCheck"/>, reporting all failures together.
    /// Calling it again adds to the same configuration and registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A default <see cref="ISecurityEventRecorder"/> (per scope) is registered only when none is registered yet. It logs and counts each event, so the host
    /// must register logging and metrics, as every .NET host builder does; a host without them, or with an <see cref="ISecurityEventSink"/> and no
    /// <c>AddYafInfrastructure</c>, does not start. <see cref="TimeProvider.System"/> is registered only when no <see cref="TimeProvider"/> is registered
    /// yet. An <see cref="IBusinessEventRecorder"/> that drops every event (a singleton) is registered only when none is registered yet; a context
    /// that stores business events replaces it. An <see cref="IDispatcher"/> registered afterwards replaces YAF's for application code; domain events are still published through YAF's dispatcher.
    /// <para>
    /// It registers, per scope and each only when none is registered yet, the scope that an entry point begins the execution context in, as the
    /// <see cref="IExecutionContextAccessor"/>, and the <see cref="ITenantScope"/>. An accessor the host registered first is kept; the tenant
    /// scope reads whichever accessor the container resolves. A scope that no entry point began has no context: reading
    /// <see cref="IExecutionContextAccessor.Current"/> throws <see cref="MissingExecutionContextException"/>, and the tenant scope has no tenant.
    /// It registers the <see cref="ITenantElevation"/> per scope, which makes YAF's tenant scope cross-tenant while an elevation is open.
    /// </para>
    /// <para>
    /// It registers the <see cref="IPermissionEvaluator"/> (per scope) over the app's <see cref="IPrivilegeSource"/>, which denies every check while no
    /// source is registered, and the <see cref="IPrivilegeCacheInvalidator"/> of its cache.
    /// </para>
    /// <para>
    /// It registers <see cref="PrivilegeCacheOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Authorization:PrivilegeCache</c> (keys <c>:Lifetime</c>, <c>:StaleOnError</c> and <c>:MaxEntries</c>) of the host's configuration;
    /// without an <see cref="IConfiguration"/> the defaults stand. A value that does not convert or is out of range fails startup with a message
    /// that names the key.
    /// </para>
    /// <para>
    /// It registers <see cref="StepUpOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the section
    /// <c>Auth:StepUp</c>: its lists are the values of the children of the keys <c>Auth:StepUp:RequiredAmr</c> and <c>Auth:StepUp:RequiredAcr</c>;
    /// without them, or without an <see cref="IConfiguration"/>, no step-up is required.
    /// </para>
    /// <para>
    /// It registers <see cref="PipelineOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Yaf:Pipeline</c>: <c>Yaf:Pipeline:DefaultTimeout</c> is the limit of <see cref="TimeoutMiddleware{TRequest, TResult}"/> for a
    /// request without <see cref="TimeoutAttribute"/>; unset, such a request has no limit. A value that is not a positive time span of at most
    /// about 49 days fails startup with a message that names the key.
    /// </para>
    /// <para>
    /// It registers <see cref="YafActivity"/> (a singleton) and, only when no <see cref="IRedactorProvider"/> is registered yet, an erasing fallback:
    /// <c>Public</c> and <c>Internal</c> values pass as they are, every other classified value is erased. <c>AddYafRedaction</c> replaces it with YAF's
    /// redaction policy.
    /// </para>
    /// <para>
    /// It registers a log enricher (<c>12</c> §1 rule 7) that adds the values of the execution context's log scope to each record written inside
    /// it, once the host enables enrichment; the enricher is also a logger provider that writes nothing, through which it reads the scope.
    /// </para>
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <param name="configure">Names the handler assemblies and the pipeline.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="InvalidOperationException">A named assembly has no generated handler registry.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafApplication(app => app
    ///     .AddHandlersFrom&lt;CreateSessionCommand&gt;()
    ///     .UsePipeline(p => p.Use(typeof(TenantQuotaMiddleware&lt;,&gt;))));
    /// </code>
    /// </example>
    public static IServiceCollection AddYafApplication(this IServiceCollection services, Action<YafApplicationBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var registrations = services
            .Where(descriptor => descriptor.ServiceType == typeof(ApplicationRegistrations) && !descriptor.IsKeyedService)
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<ApplicationRegistrations>()
            .FirstOrDefault();
        if (registrations is null)
        {
            registrations = new ApplicationRegistrations();
            services.AddSingleton(registrations);
            services.AddSingleton<IStartupCheck>(new HandlerStartupCheck(registrations));
            services.AddSingleton<IStartupCheck>(new MarkupStartupCheck(registrations));
            services.AddSingleton<IStartupCheck>(provider => new ProcessRouterStartupCheck(
                registrations, provider.GetRequiredService<IServiceProviderIsService>()));
            services.AddSingleton<IStartupCheck>(provider => new IdempotencyStartupCheck(
                registrations, provider.GetRequiredService<IServiceProviderIsService>()));
            services.AddSingleton<IStartupCheck, ErrorCatalogStartupCheck>();
            services.AddSingleton<IStartupCheck, SecurityEventStartupCheck>();
            StartupChecks.Register(services);
            services.TryAddScoped<ISecurityEventRecorder, DefaultSecurityEventRecorder>();
            services.TryAddSingleton<IBusinessEventRecorder, NullBusinessEventRecorder>();
            services.TryAddScoped<ExecutionContextScope>();
            services.TryAddScoped<IExecutionContextAccessor>(provider => provider.GetRequiredService<ExecutionContextScope>());
            services.TryAddScoped<IExecutionContextScopeFactory>(provider => provider.GetRequiredService<ExecutionContextScope>());
            services.TryAddScoped<TenantScope>();
            services.TryAddScoped<ITenantScope>(provider => provider.GetRequiredService<TenantScope>());
            services.TryAddScoped<ITenantElevation, TenantElevation>();
            services.AddSingleton<IPipelineDescriptor>(_ => registrations.Pipeline.Build());
            services.AddScoped<Dispatcher>();
            services.AddScoped<IDispatcher>(provider => provider.GetRequiredService<Dispatcher>());
            services.AddScoped<IAggregateTracker, AggregateTracker>();
            services.AddScoped<IDomainEventPublisher, DomainEventPublisher>();
            // A factory, so that a host whose IUnitOfWork comes with persistence later, or not at all, still passes validation on build:
            // the unit of work is resolved when an entry point first runs, as the dispatcher resolves UnitOfWorkMiddleware per request.
            services.AddScoped(provider => new UnitOfWorkScope(provider.GetRequiredService<IUnitOfWork>()));
            services.AddScoped<EntryPointPipeline>();
            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton<IErrorCatalogAssemblySource, LoadedAssemblySource>();
            services.AddSingleton<IErrorCatalogProvider, ErrorCatalogProvider>();
            services.AddSingleton<PrivilegeCache>();
            services.TryAddSingleton<IPrivilegeCacheInvalidator>(provider => provider.GetRequiredService<PrivilegeCache>());
            services.TryAddScoped<IPermissionEvaluator, PermissionEvaluator>();
            AddPrivilegeCacheOptions(services);
            AddStepUpOptions(services);
            AddPipelineOptions(services);
            services.TryAddSingleton<IRedactorProvider, ErasingRedactorProvider>();
            services.TryAddSingleton<YafActivity>();
            services.TryAddSingleton<ExecutionContextLogEnricher>();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ILogEnricher, ExecutionContextLogEnricher>(
                provider => provider.GetRequiredService<ExecutionContextLogEnricher>()));
            services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, ExecutionContextLogEnricher>(
                provider => provider.GetRequiredService<ExecutionContextLogEnricher>()));
        }

        configure(new YafApplicationBuilder(services, registrations));
        return services;
    }

    /// <summary>
    /// Registers a switch that weakens a control (<c>09</c> §9) in the <see cref="UnsafeOptionsRegistry"/>, and, once, the startup check that
    /// reads it, <see cref="SecurityOptions"/> (section <c>Security</c>) and the startup runner, so that a host without
    /// <see cref="AddYafApplication"/> refuses the switch as well.
    /// </summary>
    /// <remarks>
    /// The check reads <paramref name="key"/> as a boolean; unset is <see langword="false"/>. Outside Development a switch that is on stops the
    /// start unless <c>Security:AcknowledgedUnsafe</c> lists its key. A switch that is on and acknowledged, or on in Development, logs a startup
    /// warning and records a <see cref="SecurityEventTypes.ConfigInsecureFlag"/> security event, which needs an
    /// <see cref="ISecurityEventRecorder"/>: outside Development a host without one does not start, and its failure names
    /// <see cref="AddYafApplication"/>. A value that is not <c>true</c> or <c>false</c> stops the start in every environment.
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <param name="key">The switch's configuration key, such as <c>Persistence:DisableRowLevelSecurity</c>; its last segment starts with
    /// <c>Allow</c> or <c>Disable</c>.</param>
    /// <param name="reason">What the switch is for and what it weakens.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not named <c>Allow…</c> or <c>Disable…</c> in its last segment, or
    /// <paramref name="key"/> or <paramref name="reason"/> is empty.</exception>
    /// <example>
    /// <code language="csharp">
    /// services.AddYafUnsafeOption("Persistence:DisableRowLevelSecurity", "Serves a database whose tenant tables have no row-level security policy.");
    /// </code>
    /// </example>
    public static IServiceCollection AddYafUnsafeOption(this IServiceCollection services, string key, string reason)
    {
        ArgumentNullException.ThrowIfNull(services);

        var registry = services
            .Where(descriptor => descriptor.ServiceType == typeof(UnsafeOptionsRegistry) && !descriptor.IsKeyedService)
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<UnsafeOptionsRegistry>()
            .FirstOrDefault();
        var first = registry is null;
        registry ??= new UnsafeOptionsRegistry();
        registry.Register(key, reason);
        if (first)
        {
            services.AddSingleton(registry);
            services.AddSingleton<IStartupCheck>(provider => new UnsafeOptionsStartupCheck(
                registry,
                provider.GetRequiredService<IOptions<SecurityOptions>>(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetService<IConfiguration>() is { } configuration ? name => configuration[name] : _ => null,
                provider.GetService<IHostEnvironment>(),
                provider.GetService<ILoggerFactory>()));
            services.AddYafOptions<SecurityOptions>(SecuritySection);
        }

        return services;
    }

    // The keys and messages of plan 0018 (T86) stay; a value that the binder cannot convert fails startup naming its key (plan 0020, T10).
    private static void AddPrivilegeCacheOptions(IServiceCollection services) =>
        services.AddYafOptions<PrivilegeCacheOptions>(PrivilegeCacheSection)
            .Validate(static options => options.Lifetime > TimeSpan.Zero,
                $"{PrivilegeCacheSection}:Lifetime must be a positive time span, such as 00:01:00.")
            .Validate(static options => options.StaleOnError >= TimeSpan.Zero,
                $"{PrivilegeCacheSection}:StaleOnError must be a time span of zero or more, such as 00:00:30.")
            .Validate(static options => options.MaxEntries >= 1, $"{PrivilegeCacheSection}:MaxEntries must be a whole number of at least 1.");

    // The two lists are the values of their sections' children, such as Auth:StepUp:RequiredAmr:0 (plan 0018, T86 and T13).
    private static void AddStepUpOptions(IServiceCollection services) => services.AddYafOptions<StepUpOptions>(StepUpSection);

    // Unset means no limit for a request without [Timeout] (plan 0020, Q6).
    private static void AddPipelineOptions(IServiceCollection services) => services.AddYafOptions<PipelineOptions>(PipelineSection);
}
