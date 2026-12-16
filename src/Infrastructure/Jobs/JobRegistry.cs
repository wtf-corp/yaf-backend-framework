using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Jobs;

// The job types of a host by their stable names (07 §1), each with its one handler. Filled while the host is built by AddHandlersFrom, so a
// type it refuses stops the start, and completed with the JobHandlerRegistration services of packages that bring a job of their own when the
// container first resolves it (plan 0032, T19). Read once the host runs.
internal sealed class JobRegistry
{
    // With "system:job:" it fills the 200 characters of the actor columns (07 §1).
    internal const int MaxNameLength = 189;

    private readonly Dictionary<string, Entry> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, Entry> _byType = [];
    private readonly HashSet<Assembly> _handlerAssemblies = [];

    public IReadOnlyCollection<Entry> Jobs => _byType.Values;

    // Refuses a type without [Job], one whose name is over the bound or another type's, a second handler of one type and, until YAF2001 and
    // YAF2004 (M10), a type with a [SecretData] member (Q8). The same handler of the same type again is returned as it is.
    public Entry Add(JobHandlerRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        var type = registration.JobType;
        if (_byType.TryGetValue(type, out var registered))
        {
            return registered.Handler.HandlerType == registration.HandlerType
                ? registered
                : throw new InvalidOperationException(
                    $"Job type {type} has two handlers, {registered.Handler.HandlerType} and {registration.HandlerType}: a job has exactly one.");
        }

        var name = type.GetCustomAttribute<JobAttribute>(inherit: false)?.Name
            ?? throw new InvalidOperationException($"Job type {type} has no [Job(name)]: give it the stable name its rows are stored under.");
        if (name.Length > MaxNameLength)
        {
            throw new InvalidOperationException(
                $"The name of job type {type} has {name.Length} characters, and at most {MaxNameLength} are allowed: give it a shorter [Job(name)].");
        }

        if (_byName.TryGetValue(name, out var other))
        {
            throw new InvalidOperationException(
                $"Job types {other.Type} and {type} have the same name {name}: give each a [Job(name)] of its own.");
        }

        var members = Members(type).ToList();
        if (members.FirstOrDefault(member => member.Attribute is SecretDataAttribute) is { Name: { } secret })
        {
            throw new InvalidOperationException(
                $"Job type {type} has a [SecretData] member, {secret}: a secret is never stored in a job (07 §1). Pass an id and read it in the handler.");
        }

        var entry = new Entry(type, name, registration,
            members.Any(member => member.Attribute is PersonalDataAttribute or SensitivePersonalDataAttribute));
        _byName.Add(name, entry);
        _byType.Add(type, entry);
        return entry;
    }

    // A registry with this one's jobs and those of the registrations, which the container holds as services.
    public JobRegistry With(IEnumerable<JobHandlerRegistration> registrations)
    {
        var registry = new JobRegistry();
        foreach (var registration in _byType.Values.Select(entry => entry.Handler).Concat(registrations))
        {
            registry.Add(registration);
        }

        return registry;
    }

    public bool TryFind(string name, [NotNullWhen(true)] out Entry? entry) => _byName.TryGetValue(name, out entry);

    public bool TryFind(Type type, [NotNullWhen(true)] out Entry? entry) => _byType.TryGetValue(type, out entry);

    // Whether the handlers of the assembly are still to be added; true once per assembly.
    public bool TryAddHandlerAssembly(Assembly assembly) => _handlerAssemblies.Add(assembly);

    // The classification of the public properties and of the constructor parameters, which a positional record may carry instead.
    private static IEnumerable<(string Name, DataClassificationAttribute? Attribute)> Members(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => (property.Name, property.GetCustomAttribute<DataClassificationAttribute>()))
            .Concat(type.GetConstructors().SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => (parameter.Name ?? string.Empty, parameter.GetCustomAttribute<DataClassificationAttribute>())));

    // One job type: its stable name, its handler, and whether a member holds personal data, so that its payload is encrypted (07 §1).
    internal sealed record Entry(Type Type, string Name, JobHandlerRegistration Handler, bool IsClassified);
}
