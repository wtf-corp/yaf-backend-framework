using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging;

namespace YAF.Infrastructure.Workers;

/// <summary>Registers singleton workers (<c>07</c> §4).</summary>
public static class YafSingletonWorkerExtensions
{
    /// <summary>
    /// Registers <typeparamref name="TWorker"/> as a singleton <see cref="ISingletonWorker"/>. Registering the same worker again registers
    /// nothing twice. The call registers the worker and the check of its name; it starts no loop and registers no
    /// <see cref="IDistributedLock"/>.
    /// </summary>
    /// <remarks>Two worker types with one <see cref="ISingletonWorker.Name"/> would share one lock, and one of them would never run. They are
    /// refused when the host starts, not by this call, since a name is known only once its worker is built: a startup check builds the workers
    /// and fails the start with an <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> that names the types. A migrator host
    /// is not checked.</remarks>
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

        // The runner of the startup checks, so that the refusal does not depend on AddYafApplication or AddYafOptions being called.
        StartupChecks.Register(services);
        return services;
    }
}

// Refuses two workers with one name. It resolves the workers when it runs, so that a migrator, which runs none, does not build them.
file sealed class SingletonWorkerStartupCheck(IServiceProvider provider, bool migrator) : IStartupCheck
{
    public string Name => "singleton-workers";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator)
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        var failures = provider.GetServices<ISingletonWorker>()
            .GroupBy(worker => worker.Name, StringComparer.Ordinal)
            .Where(workers => workers.Count() > 1)
            .Select(workers => $"The singleton workers {string.Join(" and ", workers.Select(worker => worker.GetType().FullName))} have one "
                + $"name, '{workers.Key}', and would share one lock: give each a name of its own.")
            .ToList();
        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
