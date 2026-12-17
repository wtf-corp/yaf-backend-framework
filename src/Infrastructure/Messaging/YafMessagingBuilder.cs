using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Registration;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging;

/// <summary>
/// Configures integration messaging inside <see cref="YafMessagingExtensions.AddYafMessaging"/>: which event types the host publishes, which
/// handlers it runs and which transport carries the messages (<c>06</c> §6).
/// </summary>
public sealed class YafMessagingBuilder
{
    private readonly IntegrationEventRegistry _registry;

    internal YafMessagingBuilder(IServiceCollection services, IntegrationEventRegistry registry)
    {
        Services = services;
        _registry = registry;
    }

    /// <summary>Gets the application's services, for the extensions of other packages, such as the outbox and inbox of a persistence package.</summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// Registers every <see cref="IIntegrationEvent"/> type of <paramref name="assembly"/>, a contracts assembly, by its wire name
    /// (<c>06</c> §2). Registering a type again does nothing.
    /// </summary>
    /// <param name="assembly">The assembly that declares the event types.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="assembly"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// A type has no <see cref="IntegrationEventAttribute"/>, has the wire name of another registered type, or has a member marked
    /// <c>[SecretData]</c>, which is never published. The message names the type.
    /// </exception>
    public YafMessagingBuilder PublishEventsFrom(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        foreach (var type in assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsInterface: false, ContainsGenericParameters: false } && typeof(IIntegrationEvent).IsAssignableFrom(type)))
        {
            _registry.Register(type);
        }

        return this;
    }

    /// <summary>
    /// Registers the integration event handlers of the assembly that declares <typeparamref name="TMarker"/>, from the registry the generator
    /// names in its <see cref="YafHandlersAttribute"/>, together with the event types they handle; each handler is also registered as a scoped
    /// service of its own type when it is not yet. No types are scanned. Registering the same assembly again does nothing.
    /// </summary>
    /// <typeparam name="TMarker">Any type of the assembly whose handlers are registered.</typeparam>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">
    /// The assembly carries no <see cref="YafHandlersAttribute"/>, or the type it names is not an <see cref="IHandlerRegistry"/>; two handler
    /// types have one consumer name; a consumer name is over 184 characters; or an event type they handle is refused as by
    /// <see cref="PublishEventsFrom"/>.
    /// </exception>
    public YafMessagingBuilder AddHandlersFrom<TMarker>()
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
        foreach (var registration in registry.IntegrationEventHandlers)
        {
            _registry.AddHandler(registration);
            Services.TryAddScoped(registration.HandlerType);
        }

        return this;
    }

    /// <summary>
    /// Uses the transport whose key <c>Messaging:Transport</c> names, such as <c>InMemory</c>: each transport package registers its
    /// <see cref="IMessageTransport"/> under its key, and the host's <see cref="IMessageTransport"/> is the one under the configured key,
    /// created when it is first resolved. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// Outside a migrator host the start fails, naming <c>Messaging:Transport</c> and the package to reference, when no transport is
    /// registered under the configured key. A migrator host checks and resolves no transport.
    /// </remarks>
    /// <returns>This builder.</returns>
    public YafMessagingBuilder UseTransportFromConfiguration()
    {
        if (Services.Any(descriptor => descriptor.ServiceType == typeof(IMessageTransport) && !descriptor.IsKeyedService))
        {
            return this;
        }

        Services.AddSingleton(provider => provider.GetRequiredKeyedService<IMessageTransport>(
            provider.GetRequiredService<IOptions<MessagingOptions>>().Value.Transport
                ?? throw new InvalidOperationException("Messaging:Transport is not set; a migrator host resolves no transport.")));

        // The descriptors are read when the container is built, so a migrator worker added after AddYafMessaging is seen.
        var services = Services;
        Services.AddSingleton<IStartupCheck>(provider => new TransportStartupCheck(provider, MigratorHost.IsMigrator(services)));
        return this;
    }
}

// Fails the start when no package registered a transport under the key of Messaging:Transport (10 §1 rule 7). A missing key is reported by
// MessagingOptionsValidation, so the options are built here without their validators.
file sealed class TransportStartupCheck(IServiceProvider provider, bool isMigrator) : IStartupCheck
{
    public string Name => "messaging-transport";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        string? key;
        try
        {
            key = isMigrator
                ? null
                : new OptionsFactory<MessagingOptions>(
                    provider.GetServices<IConfigureOptions<MessagingOptions>>(), provider.GetServices<IPostConfigureOptions<MessagingOptions>>(), [])
                    .Create(Options.DefaultName).Transport;
        }
        catch (InvalidOperationException)
        {
            // A value the binder cannot convert; the binder's message quotes it, and the validation of the section reports it by key.
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        return ValueTask.FromResult(
            string.IsNullOrWhiteSpace(key) || provider.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(IMessageTransport), key)
                ? StartupCheckResult.Ok()
                : StartupCheckResult.Failed(
                    $"Messaging:Transport names a transport no referenced package registers: reference YAF.Messaging.{key} and call its Add method.",
                    "Messaging:Transport"));
    }
}
