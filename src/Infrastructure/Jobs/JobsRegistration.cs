using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Security.Protection;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Jobs.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Processes;

namespace YAF.Infrastructure.Jobs;

// What AddYafJobs registers once per host (plan 0032, T19): the sections of jobs and cron, the job registry, and the in-process JobSignal as
// the keyed IJobSignal of JobServiceKeys.LocalSignal, which a provider's listener wakes, and as the default one, which a provider may replace;
// the scheduler, one per scope, over the store a persistence package registers (T20), with the protection of classified payloads (T21); and
// the runners of the queues with the execution of one job (T23), and the start check that a store is registered; and the readiness check of
// what the runners measure, with the 2 s timeout of 12 §6 (T27); the registry of the cron jobs and the cron trigger (T28); and the checks of
// the cron configuration, at start and on reload, with the CronJobRegistration services in the registry (T30); and the cron job
// yaf.jobs.purge (T31); and, in a host with a process manager, the jobs yaf.process.timeout, with the check of the timeout types (T34),
// and yaf.process.send (T67);
// and the hooks of YAF.Testing.Integration, which refuse to work in Production (T37).
internal static class JobsRegistration
{
    private const string AssembliesKey = "yaf.jobs.assemblies";
    private const string CronAssembliesKey = "yaf.cron.assemblies";

    // The registry of the assemblies' jobs; registered with everything else on the first call, and returned as it is on a later one.
    internal static JobRegistry Add(IServiceCollection services)
    {
        if (services.Where(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, AssembliesKey))
            .Select(descriptor => descriptor.KeyedImplementationInstance).OfType<JobRegistry>().FirstOrDefault() is { } registered)
        {
            return registered;
        }

        var registry = new JobRegistry();
        services.AddKeyedSingleton(AssembliesKey, registry);
        services.AddKeyedSingleton(CronAssembliesKey, new CronRegistry());
        services.AddSingleton(provider => provider.GetRequiredKeyedService<CronRegistry>(CronAssembliesKey)
            .With(provider.GetServices<CronJobRegistration>()));
        services.AddSingleton(provider => provider.GetRequiredKeyedService<JobRegistry>(AssembliesKey)
            .With(provider.GetServices<JobHandlerRegistration>().Concat(provider.GetRequiredService<ProcessRegistry>().Processes.Any()
                ? [JobHandlerRegistration.Create<ProcessTimeoutJob, ProcessTimeoutJobHandler>(), JobHandlerRegistration.Create<ProcessSendJob, ProcessSendJobHandler>()]
                : [])));
        services.AddScoped<ProcessTimeoutJobHandler>();

        // A factory, so that a host without AddYafApplication, and so without a dispatcher, still passes validation on build.
        services.AddScoped(provider => ActivatorUtilities.CreateInstance<ProcessSendJobHandler>(provider));
        services.AddSingleton<IStartupCheck>(provider => new ProcessTimeoutStartupCheck(provider.GetRequiredService<ProcessRegistry>()));
        services.AddSingleton<IStartupCheck>(provider => new JobRegistryStartupCheck(provider, MigratorHost.IsMigrator(services)));
        JobsOptionsRegistration.Add(services);
        services.AddSingleton<IValidateOptions<CronOptions>>(provider => new CronConfigurationValidator(provider, MigratorHost.IsMigrator(services)));
        services.AddSingleton<IStartupCheck>(provider => new CronStartupCheck(provider, MigratorHost.IsMigrator(services)));
        services.AddSingleton<JobSignal>();
        services.AddKeyedSingleton<IJobSignal>(JobServiceKeys.LocalSignal, (provider, _) => provider.GetRequiredService<JobSignal>());
        services.TryAddSingleton<IJobSignal>(provider => provider.GetRequiredService<JobSignal>());
        services.AddSingleton<JobPayloadSerializer>();
        services.TryAddScoped<JobPayloadProtection>();

        // A factory, so that a host whose IJobStore comes with persistence later still passes validation on build.
        services.TryAddScoped<IJobScheduler>(provider => ActivatorUtilities.CreateInstance<JobScheduler>(provider));

        // The descriptors are read when the container is built, so a migrator worker added after AddYafJobs is seen.
        services.AddSingleton<JobExecution>();
        services.AddSingleton<IStartupCheck>(provider => new JobStoreStartupCheck(
            provider.GetRequiredService<IServiceProviderIsService>(), MigratorHost.IsMigrator(services)));
        services.AddHostedService(provider => new JobRunner(provider, MigratorHost.IsMigrator(services)));
        services.AddHostedService(provider => new CronTrigger(provider, MigratorHost.IsMigrator(services)));
        services.AddSingleton(provider => new JobsTestHooks(provider));

        // A factory, as for IJobScheduler: the purge is registered in every host, a migrator host without a store included.
        services.AddScoped(provider => ActivatorUtilities.CreateInstance<JobsPurge>(provider));
        services.AddSingleton(CronJobRegistration.Create<JobsPurge>(JobsPurge.Name, JobsPurge.DefaultSchedule));
        services.AddSingleton<JobsBacklogMonitor>();
        services.AddHealthChecks().Add(new HealthCheckRegistration(
            JobsHealthCheck.Name,
            provider => new JobsHealthCheck(
                provider.GetRequiredService<JobsBacklogMonitor>(),
                provider.GetRequiredService<IOptions<JobsOptions>>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<IHostEnvironment>()?.IsDevelopment() == true),
            failureStatus: null,
            [YafHealthTags.Ready],
            TimeSpan.FromSeconds(2)));
        return registry;
    }

    // The registry of the assemblies' cron jobs, which Add registers (T28).
    internal static CronRegistry Cron(IServiceCollection services) =>
        services.Where(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, CronAssembliesKey))
            .Select(descriptor => descriptor.KeyedImplementationInstance).OfType<CronRegistry>().Single();

    // The ring of purpose messaging is required once a job type of the registry is classified, so a host without one needs no such key (T21).
    // Called after the configure callback of AddYafJobs, as Add is called before.
    internal static void RequireKeyRing(IServiceCollection services, JobRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        if (registry.Jobs.Any(entry => entry.IsClassified))
        {
            services.AddYafKeyPurpose(KeyPurposes.Messaging);
        }
    }
}

// Builds the registry when the host starts: nothing else resolves it before the first job, so without this check a JobHandlerRegistration
// service it refuses would not stop the start as an assembly's job does (10 §1, fail at startup). A classified job of such a service needs
// the messaging ring as well (07 §1, #1712 F1): RequireKeyRing sees only the assemblies' jobs, and the key ring check covers those, so here
// the ring must have a current key when messaging is not a required purpose. A migrator never encrypts and needs no ring.
file sealed class JobRegistryStartupCheck(IServiceProvider provider, bool migrator) : IStartupCheck
{
    private const string KeysKey = $"Encryption:Keys:{KeyPurposes.Messaging}";

    public string Name => "jobs-registry";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        JobRegistry registry;
        try
        {
            registry = provider.GetRequiredService<JobRegistry>();
        }
        catch (InvalidOperationException exception)
        {
            return ValueTask.FromResult(StartupCheckResult.Failed(exception.Message));
        }

        return ValueTask.FromResult(
            migrator || provider.GetYafKeyPurposes().Contains(KeyPurposes.Messaging)
                || registry.Jobs.FirstOrDefault(entry => entry.IsClassified) is not { } classified || HasMessagingKey()
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed($"Job {classified.Name} ({classified.Type.FullName}) has personal data, so its payload is encrypted under "
                + $"the key ring of purpose {KeyPurposes.Messaging}, which has no current key: add a 256-bit key to {KeysKey}, set "
                + $"Encryption:Current:{KeyPurposes.Messaging} to its id and call AddYafEncryption.", KeysKey));
    }

    private bool HasMessagingKey()
    {
        using var scope = provider.CreateScope();
        try
        {
            return scope.ServiceProvider.GetService<IKeyRing>()?.CurrentKeyId(KeyPurposes.Messaging) is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}

// Fails the start of a host that runs jobs and has no store or no occurrence store (plan 0032, "A host without a store"), instead of the
// first claim of each runner or the trigger's first tick; a migrator runs no runner and needs none.
file sealed class JobStoreStartupCheck(IServiceProviderIsService services, bool migrator) : IStartupCheck
{
    public string Name => "jobs-store";

    // Every host has the cron job yaf.jobs.purge (T31), so it also needs the occurrence store its trigger writes through.
    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(
        migrator || (services.IsService(typeof(IJobStore)) && services.IsService(typeof(ICronOccurrenceStore)))
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed($"AddYafJobs runs the jobs of this host from an {nameof(IJobStore)}, and its cron jobs through an "
                + $"{nameof(ICronOccurrenceStore)}, and one is not registered: call UseJobs<TContext>() in AddYafJobs with the unit-of-work context."));
}
