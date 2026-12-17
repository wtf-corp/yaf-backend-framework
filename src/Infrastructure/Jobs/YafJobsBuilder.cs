using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Processes;

namespace YAF.Infrastructure.Jobs;

/// <summary>
/// Configures background work inside <see cref="YafJobsExtensions.AddYafJobs"/>: which job handlers and cron jobs the host runs (<c>07</c> §1,
/// §3).
/// </summary>
public sealed class YafJobsBuilder
{
    private readonly JobRegistry _registry;
    private readonly CronRegistry _cron;

    internal YafJobsBuilder(IServiceCollection services, JobRegistry registry)
    {
        Services = services;
        _registry = registry;
        _cron = JobsRegistration.Cron(services);
        ProcessRegistration.Add(services);
    }

    /// <summary>Gets the application's services, for the extensions of other packages, such as the job store of a persistence package.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers the job handlers and cron jobs of the assembly that declares <typeparamref name="TMarker"/> from its generated registry, each
    /// also as a scoped service of its own type; registering an assembly again does nothing. A package's own job is a
    /// <see cref="JobHandlerRegistration"/> service.
    /// </summary>
    /// <typeparam name="TMarker">Any type of the assembly whose job handlers and cron jobs are registered.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The assembly has no generated registry, or a job type has no <see cref="JobAttribute"/>, a name over 189 characters, another type's
    /// name, a second handler or a <c>[SecretData]</c> member, or a cron job has a name over 188 characters or another cron job's name. The
    /// message names the type.
    /// </exception>
    public YafJobsBuilder AddHandlersFrom<TMarker>()
    {
        var assembly = typeof(TMarker).Assembly;
        var attribute = assembly.GetCustomAttribute<YafHandlersAttribute>()
            ?? throw new InvalidOperationException(
                $"Assembly {assembly.GetName().Name} has no [assembly: YafHandlers(...)] attribute. The handler registry generator emits it "
                + "in an assembly that references the YAF analyzers (through the YAF.Core package).");
        if (!_registry.TryAddHandlerAssembly(assembly))
        {
            return this;
        }

        var registry = Activator.CreateInstance(attribute.Registry) as IHandlerRegistry
            ?? throw new InvalidOperationException(
                $"The handler registry {attribute.Registry} named by assembly {assembly.GetName().Name} is not an IHandlerRegistry.");
        foreach (var registration in registry.JobHandlers)
        {
            _registry.Add(registration);
            Services.TryAddScoped(registration.HandlerType);
        }

        foreach (var registration in registry.CronJobs)
        {
            _cron.Add(registration);
            Services.TryAddScoped(registration.CronJobType);
        }

        return this;
    }
}
