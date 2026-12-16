using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Application.Registration;
using YAF.Core.Classification;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging;

// The integration event types of a host and its integration event handlers, by wire name (06 §2) and consumer name (06 §4). Filled while the
// host is built, by PublishEventsFrom and AddHandlersFrom, so that a type it refuses stops the start; read once the host runs.
internal sealed class IntegrationEventRegistry
{
    // With "system:consumer:" it fills the 200 characters of the actor columns (06 §4).
    internal const int MaxConsumerNameLength = 184;

    private readonly Dictionary<string, Entry> _byWireName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, Entry> _byType = [];
    private readonly Dictionary<string, Type> _consumers = new(StringComparer.Ordinal);
    private readonly List<IntegrationEventHandlerRegistration> _handlers = [];
    private readonly HashSet<Assembly> _handlerAssemblies = [];

    public IReadOnlyCollection<Entry> EventTypes => _byType.Values;

    public IReadOnlyList<IntegrationEventHandlerRegistration> Handlers => _handlers;

    // Refuses a type without [IntegrationEvent], one whose wire name another type has, and, until YAF2004 (M10), one with a [SecretData]
    // member (deviation 15). A type registered before is returned as it is.
    public Entry Register(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (_byType.TryGetValue(type, out var registered))
        {
            return registered;
        }

        var contract = type.GetCustomAttribute<IntegrationEventAttribute>()
            ?? throw new InvalidOperationException(
                $"Integration event type {type} has no [IntegrationEvent(name, version)]: give it its name on the wire.");
        if (_byWireName.TryGetValue(contract.WireName, out var other))
        {
            throw new InvalidOperationException(
                $"Integration event types {other.Type} and {type} have the same wire name {contract.WireName}: give one a name or version of its own.");
        }

        var members = Members(type).ToList();
        if (members.FirstOrDefault(member => member.Attribute is SecretDataAttribute) is { Name: { } secret })
        {
            throw new InvalidOperationException(
                $"Integration event type {type} has a [SecretData] member, {secret}: a secret is never published (06 §5). Leave it out of the contract.");
        }

        var entry = new Entry(type, contract.WireName, contract.OnParked,
            members.Any(member => member.Attribute is PersonalDataAttribute or SensitivePersonalDataAttribute));
        _byWireName.Add(entry.WireName, entry);
        _byType.Add(type, entry);
        return entry;
    }

    public bool TryFind(string wireName, [NotNullWhen(true)] out Entry? entry) => _byWireName.TryGetValue(wireName, out entry);

    // Whether the handlers of the assembly are still to be added; true once per assembly.
    public bool TryAddHandlerAssembly(Assembly assembly) => _handlerAssemblies.Add(assembly);

    // Registers the handler's event type, and refuses a consumer name over the bound or of another handler type: it keys the inbox rows
    // (06 §4). The message gives the name, as the handler of a process manager is a generated type, and the name holds the manager's.
    public void AddHandler(IntegrationEventHandlerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        Register(registration.EventType);
        if (registration.Consumer.Length > MaxConsumerNameLength)
        {
            throw new InvalidOperationException(
                $"The consumer name {registration.Consumer} of integration event handler {registration.HandlerType} has "
                + $"{registration.Consumer.Length} characters, and at most {MaxConsumerNameLength} are allowed: give the handler, or the process "
                + "manager it is generated for, a shorter one with [Consumer(name)].");
        }

        if (_consumers.TryGetValue(registration.Consumer, out var other) && other != registration.HandlerType)
        {
            throw new InvalidOperationException(
                $"Integration event handlers {other} and {registration.HandlerType} have the same consumer name {registration.Consumer}: give "
                + "each its own [Consumer(name)].");
        }

        _consumers[registration.Consumer] = registration.HandlerType;
        _handlers.Add(registration);
    }

    // The classification of the public properties and of the constructor parameters, which a positional record may carry instead.
    private static IEnumerable<(string Name, DataClassificationAttribute? Attribute)> Members(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => (property.Name, property.GetCustomAttribute<DataClassificationAttribute>()))
            .Concat(type.GetConstructors().SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => (parameter.Name ?? string.Empty, parameter.GetCustomAttribute<DataClassificationAttribute>())));

    // One integration event type: its wire name, what a parked row of it does by its attribute, and whether a member holds personal data.
    internal sealed record Entry(Type Type, string WireName, OnParked OnParked, bool IsClassified)
    {
        // Outbox:OnParked:<wire name> overrides the attribute.
        public OnParked OnParkedWith(OutboxOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            return options.OnParked.TryGetValue(WireName, out var configured) ? configured : OnParked;
        }
    }
}
