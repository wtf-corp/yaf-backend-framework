using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Processes;

// The process managers of a host by their type (04 §9), as the handler registries of AddYafApplication list them.
internal sealed class ProcessRegistry(IEnumerable<ProcessManagerRegistration> registrations)
{
    private readonly Dictionary<Type, Entry> _byType = registrations.ToDictionary(registration => registration.ProcessType, registration =>
        new Entry(registration, (ProcessStateAccess)Activator.CreateInstance(typeof(ProcessStateAccess<>).MakeGenericType(registration.StateType))!));

    public IEnumerable<ProcessManagerRegistration> Processes => _byType.Values.Select(entry => entry.Registration);

    public Entry Find(Type process) => _byType.GetValueOrDefault(process) ?? throw new InvalidOperationException(
        $"Process manager {process} is not registered: call AddHandlersFrom with its assembly in AddYafApplication.");

    // The path of the first member stored with the type that is classified other than Public or Internal, such as State.Guests.Email; null when
    // there is none. Reads every instance member and constructor parameter, the types below them and those types' own classification.
    public static string? ClassifiedMember(Type type) => ClassifiedMember(type, type.Name, []);

    private static string? ClassifiedMember(Type type, string path, HashSet<Type> visited)
    {
        if (!visited.Add(type))
        {
            return null;
        }

        var isFramework = type.Namespace is { } name && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal));
        var parts = type.GetGenericArguments().Append(type.GetElementType()).Concat(isFramework ? [] : type.GetInterfaces().Append(type.BaseType));
        return IsClassified(type)
            ? path
            : parts.OfType<Type>().Select(part => ClassifiedMember(part, path, visited))
                .Concat((isFramework ? [] : Members(type)).Select(member => IsClassified(member.Attributes)
                    ? $"{path}.{member.Name}"
                    : ClassifiedMember(member.Type, $"{path}.{member.Name}", visited)))
                .FirstOrDefault(found => found is not null);
    }

    private static IEnumerable<(string? Name, Type Type, ICustomAttributeProvider Attributes)> Members(Type type)
    {
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        return type.GetProperties(Instance).Select(property => ((string?)property.Name, property.PropertyType, (ICustomAttributeProvider)property))
            .Concat(type.GetFields(Instance).Select(field => ((string?)field.Name, field.FieldType, (ICustomAttributeProvider)field)))
            .Concat(type.GetConstructors(Instance).SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => (parameter.Name, parameter.ParameterType, (ICustomAttributeProvider)parameter)));
    }

    private static bool IsClassified(ICustomAttributeProvider member) =>
        member.GetCustomAttributes(typeof(DataClassificationAttribute), inherit: true).Cast<DataClassificationAttribute>()
            .Any(attribute => attribute.Classification != YafTaxonomy.Public && attribute.Classification != YafTaxonomy.Internal);

    internal sealed record Entry(ProcessManagerRegistration Registration, ProcessStateAccess State);
}

// Reads and writes the state of a process manager whose state type is known only from its registration.
internal abstract class ProcessStateAccess
{
    // Fields too: a state may be written with them, as in the example of 04 §9, and one left out would be lost without a trace.
    protected static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, IncludeFields = true, Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    // The paths of the members the serializer writes and cannot read back, through neither a setter nor a constructor, such as a get-only
    // collection: the next message would find them empty and save them so. Reads the types below the state as the serializer does.
    public static IEnumerable<string> LostMembers(Type type) => LostMembers(type, type.Name, []);

    private static IEnumerable<string> LostMembers(Type type, string path, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!visited.Add(type))
        {
            return [];
        }

        var info = Json.GetTypeInfo(type);
        return info.Properties.Where(property => property.Get is not null)
            .Select(property => (Path: $"{path}.{(property.AttributeProvider as MemberInfo)?.Name ?? property.Name}", Property: property))
            .SelectMany(member => member.Property is { Set: null, AssociatedParameter: null }
                ? [member.Path]
                : LostMembers(member.Property.PropertyType, member.Path, visited))
            .Concat(new[] { info.KeyType, info.ElementType }.Concat(info.PolymorphismOptions?.DerivedTypes.Select(derived => derived.DerivedType) ?? [])
                .OfType<Type>().SelectMany(part => LostMembers(part, path, visited)));
    }

    public abstract string KeyOf(object process, object message);

    public abstract void Restore(object process, string data);

    public abstract string Write(object process);
}

internal sealed class ProcessStateAccess<TState> : ProcessStateAccess
    where TState : ProcessState, new()
{
    public override string KeyOf(object process, object message) => ((ProcessManager<TState>)process).Correlation.KeyOf(message);

    public override void Restore(object process, string data) => ((ProcessManager<TState>)process).CurrentState =
        JsonSerializer.Deserialize<TState>(data, Json) ?? throw new InvalidOperationException($"The stored state {typeof(TState)} is null.");

    public override string Write(object process) => JsonSerializer.Serialize(((ProcessManager<TState>)process).CurrentState, Json);
}
