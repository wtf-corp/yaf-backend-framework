using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Idempotency;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security.Protection;

namespace YAF.Application;

/// <summary>
/// Configures the application layer inside <see cref="YafApplicationServiceCollectionExtensions.AddYafApplication"/>: which assemblies'
/// handlers are registered, which capability catalogues declare its permissions and in which order the middleware runs.
/// </summary>
public sealed class YafApplicationBuilder
{
    private readonly IServiceCollection _services;
    private readonly ApplicationRegistrations _registrations;
    private readonly CapabilityProvider _capabilities;

    internal YafApplicationBuilder(IServiceCollection services, ApplicationRegistrations registrations)
    {
        _services = services;
        _registrations = registrations;
        _capabilities = services
            .Where(descriptor => descriptor.ServiceType == typeof(CapabilityProvider) && !descriptor.IsKeyedService)
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<CapabilityProvider>()
            .FirstOrDefault()
            ?? Register(services, new CapabilityProvider());
    }

    /// <summary>
    /// Registers the features and permissions that the public static <see cref="Feature"/> fields of <typeparamref name="TCatalog"/> declare,
    /// read once, now. The built-in feature <c>yaf</c> with the privileged permission <c>cross-tenant</c> is registered whether this is called
    /// or not. Registering the same catalogue again does nothing.
    /// </summary>
    /// <typeparam name="TCatalog">The capability catalogue.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// A feature's name is already registered or appears twice in the catalogue, a feature declares a permission twice, a field is
    /// <see langword="null"/>, or a name is not lower-case letters, digits and <c>-</c> (<c>.</c> too for a permission). One message names
    /// every such fault of the catalogue.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafApplication(app => app
    ///     .AddHandlersFrom&lt;CreateSessionCommand&gt;()
    ///     .AddCapabilities&lt;Capabilities&gt;());
    /// </code>
    /// </example>
    public YafApplicationBuilder AddCapabilities<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicFields)] TCatalog>()
        where TCatalog : ICapabilityCatalog
    {
        _capabilities.Add(typeof(TCatalog));
        return this;
    }

    /// <summary>
    /// Registers <see cref="QuietHours"/> as a singleton over the host's <see cref="TimeProvider"/>, with <see cref="QuietHoursOptions"/>
    /// bound from the section <c>QuietHours</c> and validated at startup (<c>07</c> §2). Calling it again registers nothing twice.
    /// </summary>
    /// <returns>This builder.</returns>
    /// <remarks>The section has no defaults: a missing start, end or time zone, or a zone the host does not know, fails startup naming the key.</remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafApplication(app => app
    ///     .AddHandlersFrom&lt;SessionReminder&gt;()
    ///     .AddQuietHours());
    /// </code>
    /// </example>
    public YafApplicationBuilder AddQuietHours()
    {
        _services.AddYafOptions<QuietHoursOptions>("QuietHours");
        _services.TryAddSingleton<QuietHours>();
        return this;
    }

    /// <summary>
    /// Registers the handlers of the assembly that declares <typeparamref name="TMarker"/>, from the registry the generator names in its
    /// <see cref="YafHandlersAttribute"/>. No types are scanned. Registering the same assembly again does nothing.
    /// </summary>
    /// <typeparam name="TMarker">Any type of the assembly whose handlers are registered.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The assembly carries no <see cref="YafHandlersAttribute"/> (it does not reference the YAF analyzers), or the type it names is not an
    /// <see cref="IHandlerRegistry"/> with a public parameterless constructor.
    /// </exception>
    public YafApplicationBuilder AddHandlersFrom<TMarker>()
    {
        var assembly = typeof(TMarker).Assembly;
        var attribute = assembly.GetCustomAttribute<YafHandlersAttribute>()
            ?? throw new InvalidOperationException(
                $"Assembly {assembly.GetName().Name} has no [assembly: YafHandlers(...)] attribute. The handler registry generator emits it "
                + "in an assembly that references the YAF analyzers (through the YAF.Core package).");
        return AddHandlers(assembly, attribute.Registry);
    }

    /// <summary>
    /// Registers the handlers of <paramref name="assembly"/> from a new instance of <paramref name="registryType"/>, once per assembly: the
    /// type is checked first, and the instance is created only for an assembly not yet added.
    /// </summary>
    /// <param name="assembly">The assembly whose handlers the registry registers.</param>
    /// <param name="registryType">The registry type the assembly's <see cref="YafHandlersAttribute"/> names.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="registryType"/> is not an <see cref="IHandlerRegistry"/> with a public parameterless constructor.
    /// </exception>
    internal YafApplicationBuilder AddHandlers(
        Assembly assembly, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] Type registryType)
    {
        if (!typeof(IHandlerRegistry).IsAssignableFrom(registryType) || registryType.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"The handler registry {registryType} named by assembly {assembly.GetName().Name} is not an IHandlerRegistry with a public "
                + "parameterless constructor.");
        }

        return _registrations.TryAddAssembly(assembly) ? Register((IHandlerRegistry)Activator.CreateInstance(registryType)!) : this;
    }

    /// <summary>Registers the handlers of <paramref name="assembly"/> from <paramref name="registry"/>, once per assembly.</summary>
    /// <param name="assembly">The assembly whose handlers <paramref name="registry"/> registers.</param>
    /// <param name="registry">The assembly's handler registry.</param>
    /// <returns>This builder.</returns>
    internal YafApplicationBuilder AddHandlers(Assembly assembly, IHandlerRegistry registry) =>
        _registrations.TryAddAssembly(assembly) ? Register(registry) : this;

    private static CapabilityProvider Register(IServiceCollection services, CapabilityProvider capabilities)
    {
        services.AddSingleton(capabilities);
        services.AddSingleton<ICapabilityProvider>(capabilities);
        return capabilities;
    }

    private YafApplicationBuilder Register(IHandlerRegistry registry)
    {
        registry.Register(_services);
        _registrations.Add(registry);

        // A classified result of an idempotent command is stored under the ring of purpose idempotency (04 §6; 09 §6; plan 0038, Q4).
        if (registry.DeclaredRequests.Any(IdempotencyStartupCheck.NeedsProtection))
        {
            _services.AddYafKeyPurpose(KeyPurposes.Idempotency);
        }

        return this;
    }

    /// <summary>Registers request middleware explicitly and in order, outermost first; later calls continue the same order.</summary>
    /// <param name="configure">Adds the steps to the pipeline.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">A step is not a middleware type, or is registered twice, also across calls.</exception>
    /// <exception cref="InvalidOperationException">An anchor of an insertion is not registered.</exception>
    public YafApplicationBuilder UsePipeline(Action<PipelineBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(_registrations.Pipeline);
        return this;
    }
}
