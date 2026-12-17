using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging;

namespace YAF.Infrastructure.Workers;

/// <summary>Registers singleton workers (<c>07</c> §4).</summary>
public static class YafSingletonWorkerExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TWorker"/> as a singleton <see cref="ISingletonWorker"/> and the hosted service that runs the workers of
    /// this host while it holds their locks. Registering the same worker again registers nothing twice. The call registers no
    /// <see cref="IDistributedLock"/>; a persistence package does.
    /// </summary>
    /// <remarks>
    /// <para>Every instance asks for the lock of each worker every five seconds, so another one takes over within seconds once the holder stops
    /// or loses the lock. A run that throws is logged by the exception's type, and the worker is tried again, on this instance or on another.
    /// Each worker's loop has the heartbeat <c>yaf.singleton.&lt;name&gt;</c>, which <c>AddYafInfrastructure</c> makes part of liveness: a long
    /// run does not stall it, but a run that blocks its thread, or that goes on after it was cancelled, does.</para>
    /// <para>The start of the host fails with an <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> when no
    /// <see cref="IDistributedLock"/> is registered, when two worker types have one <see cref="ISingletonWorker.Name"/>: they would share
    /// one lock, and one of them would never run, and when a worker's <see cref="ISingletonWorker.Interval"/> is zero or less: it would run in a
    /// loop without a pause. A migrator host runs no worker and is not checked.</para>
    /// </remarks>
    /// <typeparam name="TWorker">The worker; its constructor takes no scoped service.</typeparam>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafSingletonWorker&lt;SeatSweeper&gt;();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafSingletonWorker<TWorker>(this IServiceCollection services)
        where TWorker : class, ISingletonWorker
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISingletonWorker, TWorker>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStartupCheck, SingletonWorkerStartupCheck>(
            provider => new SingletonWorkerStartupCheck(provider, MigratorHost.IsMigrator(services))));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, SingletonWorkerHost>(
            provider => new SingletonWorkerHost(provider, MigratorHost.IsMigrator(services))));

        // The runner of the startup checks, so that the refusal does not depend on AddYafApplication or AddYafOptions being called.
        StartupChecks.Register(services);
        return services;
    }
}

// Refuses a host without a lock, two workers with one name, and a worker without a pause. It resolves them when it runs, so that a migrator,
// which runs no worker, does not build them.
file sealed class SingletonWorkerStartupCheck(IServiceProvider provider, bool migrator) : IStartupCheck
{
    public string Name => "singleton-workers";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator)
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        var all = provider.GetServices<ISingletonWorker>().ToList();
        var failures = all
            .GroupBy(worker => worker.Name, StringComparer.Ordinal)
            .Where(workers => workers.Count() > 1)
            .Select(workers => $"The singleton workers {string.Join(" and ", workers.Select(worker => worker.GetType().FullName))} have one "
                + $"name, '{workers.Key}', and would share one lock: give each a name of its own.")
            .ToList();
        failures.AddRange(all.Where(worker => worker.Interval <= TimeSpan.Zero)
            .Select(worker => $"The singleton worker {worker.GetType().FullName} has an {nameof(ISingletonWorker.Interval)} of "
                + $"{worker.Interval}, and would run in a loop without a pause: give it a positive {nameof(ISingletonWorker.Interval)}."));
        if (provider.GetService<IDistributedLock>() is null)
        {
            failures.Add($"The singleton workers of this host need an {nameof(IDistributedLock)}, and none is registered: call "
                + "AddYafLeaseLock<TContext>() with the unit-of-work context beside AddYafSingletonWorker.");
        }

        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
