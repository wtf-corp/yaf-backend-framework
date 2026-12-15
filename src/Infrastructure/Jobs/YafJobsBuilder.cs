using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Jobs;
using YAF.Application.Registration;

namespace YAF.Infrastructure.Jobs;

/// <summary>
/// Configures background work inside <see cref="YafJobsExtensions.AddYafJobs"/>: which job handlers the host runs (<c>07</c> §1).
/// </summary>
public sealed class YafJobsBuilder
{
    private readonly JobRegistry _registry;

    internal YafJobsBuilder(IServiceCollection services, JobRegistry registry)
    {
        Services = services;
        _registry = registry;
    }

    /// <summary>Gets the application's services, for the extensions of other packages, such as the job store of a persistence package.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers the job handlers of the assembly that declares <typeparamref name="TMarker"/>, from the registry the generator names in its
    /// <see cref="YafHandlersAttribute"/>, together with the job types they run; each handler is also registered as a scoped service of its
    /// own type when it is not yet. No types are scanned. Registering the same assembly again does nothing.
    /// </summary>
    /// <remarks>
    /// A package that brings a job of its own registers a <see cref="JobHandlerRegistration"/> as a service instead; the host runs it beside
    /// the jobs of the assemblies named here, and the same rules refuse it when the host starts.
    /// </remarks>
    /// <typeparam name="TMarker">Any type of the assembly whose job handlers are registered.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The assembly carries no <see cref="YafHandlersAttribute"/>, or the type it names is not an <see cref="IHandlerRegistry"/>; or a job
    /// type has no <see cref="JobAttribute"/>, has the name of another job type, has a second handler or has a member marked
    /// <c>[SecretData]</c>, which is never stored. The message names the type.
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

        return this;
    }
}
