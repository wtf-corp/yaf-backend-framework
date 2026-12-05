using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;

namespace YAF.Application;

/// <summary>Adds the YAF application layer to a service collection.</summary>
public static class YafApplicationServiceCollectionExtensions
{
    private const string LifetimeKey = "Authorization:PrivilegeCache:Lifetime";
    private const string StaleOnErrorKey = "Authorization:PrivilegeCache:StaleOnError";
    private const string MaxEntriesKey = "Authorization:PrivilegeCache:MaxEntries";
    private const string RequiredAmrKey = "Auth:StepUp:RequiredAmr";
    private const string RequiredAcrKey = "Auth:StepUp:RequiredAcr";

    /// <summary>
    /// Adds the application layer: the dispatcher, the aggregate tracker and the domain event publisher (each per scope), the handlers of the assemblies the builder
    /// names, the pipeline order, the error catalogue of the loaded services (<see cref="IErrorCatalogProvider"/>) and startup checks that stop the host when
    /// a request type has no handler or more than one, when two errors of the catalogue share a code, and when a declared request has a
    /// <see cref="MarkupAttribute"/> member, as no markup sanitizer exists yet. It registers the runner that, before any hosted service starts,
    /// validates the options registered through <c>AddYafOptions</c> and runs every <see cref="IStartupCheck"/>, reporting all failures together.
    /// Calling it again adds to the same configuration and registers nothing twice.
    /// </summary>
    /// <remarks>
    /// A default <see cref="ISecurityEventRecorder"/> (per scope) is registered only when none is registered yet. It logs and counts each event, so the host
    /// must register logging and metrics, as every .NET host builder does; a host without them, or with an <see cref="ISecurityEventSink"/> and no
    /// <c>AddYafInfrastructure</c>, does not start. <see cref="TimeProvider.System"/> is registered only when no <see cref="TimeProvider"/> is registered
    /// yet. An <see cref="IDispatcher"/> registered afterwards replaces YAF's for application code; domain events are still published through YAF's dispatcher.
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
    /// It registers <see cref="PrivilegeCacheOptions"/>, read from the keys <c>Authorization:PrivilegeCache:Lifetime</c>, <c>:StaleOnError</c> and
    /// <c>:MaxEntries</c> of the host's configuration when they are set; without an <see cref="IConfiguration"/>
    /// the defaults stand. A value that does not parse or is out of range fails startup with a message that names the key.
    /// </para>
    /// <para>
    /// It registers <see cref="StepUpOptions"/>, whose lists are the values of the children of the keys <c>Auth:StepUp:RequiredAmr</c> and
    /// <c>Auth:StepUp:RequiredAcr</c>; without them, or without an <see cref="IConfiguration"/>, no step-up is required.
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
            services.AddSingleton<IHostedService>(new HandlerStartupCheck(registrations));
            services.AddSingleton<IHostedService>(new MarkupStartupCheck(registrations));
            services.AddSingleton<IHostedService, ErrorCatalogStartupCheck>();
            services.AddSingleton<IHostedService, SecurityEventStartupCheck>();
            StartupChecks.Register(services);
            services.TryAddScoped<ISecurityEventRecorder, DefaultSecurityEventRecorder>();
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
            services.TryAddSingleton(TimeProvider.System);
            services.AddSingleton<IErrorCatalogAssemblySource, LoadedAssemblySource>();
            services.AddSingleton<IErrorCatalogProvider, ErrorCatalogProvider>();
            services.AddSingleton<PrivilegeCache>();
            services.TryAddSingleton<IPrivilegeCacheInvalidator>(provider => provider.GetRequiredService<PrivilegeCache>());
            services.TryAddScoped<IPermissionEvaluator, PermissionEvaluator>();
            AddPrivilegeCacheOptions(services);
            AddStepUpOptions(services);
        }

        configure(new YafApplicationBuilder(services, registrations));
        return services;
    }

    // Each key is read through the configuration's indexer, as the binder is not in the shared framework (plan 0018, T86). A value that
    // does not parse becomes one out of range, which the checks report with its key.
    private static void AddPrivilegeCacheOptions(IServiceCollection services) =>
        services.AddOptions<PrivilegeCacheOptions>()
            .Configure<IServiceProvider>(static (options, provider) =>
            {
                if (provider.GetService<IConfiguration>() is not { } configuration)
                {
                    return;
                }

                if (configuration[LifetimeKey] is { } lifetime)
                {
                    options.Lifetime = ParseTimeSpan(lifetime);
                }

                if (configuration[StaleOnErrorKey] is { } staleOnError)
                {
                    options.StaleOnError = ParseTimeSpan(staleOnError);
                }

                if (configuration[MaxEntriesKey] is { } maxEntries)
                {
                    options.MaxEntries = int.TryParse(maxEntries, NumberStyles.Integer, CultureInfo.InvariantCulture, out var entries) ? entries : 0;
                }
            })
            .Validate(static options => options.Lifetime > TimeSpan.Zero, $"{LifetimeKey} must be a positive time span, such as 00:01:00.")
            .Validate(static options => options.StaleOnError >= TimeSpan.Zero, $"{StaleOnErrorKey} must be a time span of zero or more, such as 00:00:30.")
            .Validate(static options => options.MaxEntries >= 1, $"{MaxEntriesKey} must be a whole number of at least 1.")
            .ValidateOnStart();

    // The two lists are the values of their sections' children, such as Auth:StepUp:RequiredAmr:0 (plan 0018, T86 and T13).
    private static void AddStepUpOptions(IServiceCollection services) =>
        services.AddOptions<StepUpOptions>()
            .Configure<IServiceProvider>(static (options, provider) =>
            {
                if (provider.GetService<IConfiguration>() is not { } configuration)
                {
                    return;
                }

                AddChildren(configuration.GetSection(RequiredAmrKey), options.RequiredAmr);
                AddChildren(configuration.GetSection(RequiredAcrKey), options.RequiredAcr);
            });

    private static void AddChildren(IConfigurationSection section, IList<string> values)
    {
        foreach (var child in section.GetChildren())
        {
            if (child.Value is { } value)
            {
                values.Add(value);
            }
        }
    }

    private static TimeSpan ParseTimeSpan(string value) =>
        TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : TimeSpan.MinValue;
}
