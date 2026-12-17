using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Compliance.Classification;
using YAF.Application;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain;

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
    // there is none. Reads every instance member and constructor parameter, the types below them and those types' own classification. The result
    // type of a request, the argument of IRequest<> and ICommand<>, is not stored with it and is not read.
    public static string? ClassifiedMember(Type type) => ClassifiedMember(type, type.Name, []);

    private static string? ClassifiedMember(Type type, string path, HashSet<Type> visited)
    {
        if (!visited.Add(type))
        {
            return null;
        }

        var isFramework = type.Namespace is { } name && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal));
        var parts = type.GetGenericArguments().Append(type.GetElementType()).Concat(isFramework ? [] : type.GetInterfaces().Where(IsStored).Append(type.BaseType));
        return IsClassified(type)
            ? path
            : parts.OfType<Type>().Select(part => ClassifiedMember(part, path, visited))
                .Concat((isFramework ? [] : Members(type)).Select(member => IsClassified(member.Attributes)
                    ? $"{path}.{member.Name}"
                    : ClassifiedMember(member.Type, $"{path}.{member.Name}", visited)))
                .FirstOrDefault(found => found is not null);
    }

    private static bool IsStored(Type contract) =>
        !contract.IsGenericType || (contract.GetGenericTypeDefinition() is var definition && definition != typeof(IRequest<>) && definition != typeof(ICommand<>));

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

    // The members at which the start refuses the state, read as the serializer writes it. Undeclared: the value is written by its runtime type or
    // by a converter, so ProcessRegistry.ClassifiedMember cannot see what is stored. Lost: it is written and cannot be read back, through neither
    // a setter nor a constructor, such as a get-only collection, so the next message would find it empty and save it so. Unwritten: it is not
    // written at all, being neither public nor marked [JsonInclude], so it is as empty with each message.
    public static (IReadOnlyList<string> Undeclared, IReadOnlyList<string> Lost, IReadOnlyList<string> Unwritten) RefusedMembers(Type state)
    {
        List<string> undeclared = [], lost = [], unwritten = [];
        var visited = new HashSet<Type>();
        Read(state, state.Name);
        return (undeclared, lost, unwritten);

        void Read(Type type, string path)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            var info = Json.GetTypeInfo(type);
            if (!IsDeclared(info))
            {
                undeclared.Add(path);
            }

            if (!visited.Add(type))
            {
                return;
            }

            if (info.Kind == JsonTypeInfoKind.Object
                && !(type.Namespace is { } space && (space == "System" || space.StartsWith("System.", StringComparison.Ordinal))))
            {
                unwritten.AddRange(Unwritten(type).Select(name => $"{path}.{name}"));
            }

            foreach (var property in info.Properties.Where(property => property.Get is not null))
            {
                var member = $"{path}.{(property.AttributeProvider as MemberInfo)?.Name ?? property.Name}";
                if (property.IsExtensionData || HasOwnConverter(property))
                {
                    undeclared.Add(member);
                }
                else if (property is { Set: null, AssociatedParameter: null })
                {
                    lost.Add(member);
                }
                else
                {
                    Read(property.PropertyType, member);
                }
            }

            foreach (var part in new[] { info.KeyType, info.ElementType }.OfType<Type>())
            {
                Read(part, path);
            }
        }
    }

    // The instance members of the type and its bases that are neither public nor [JsonInclude], and so not written. What the compiler generates,
    // such as the backing field of a property or the contract of a record, is left out, as is a member that [JsonIgnore] says a public one stores.
    private static IEnumerable<string> Unwritten(Type type)
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        for (var current = type; current is not null && current != typeof(object); current = current.BaseType)
        {
            var members = current.GetFields(Declared).Where(field => !field.IsPublic).Concat<MemberInfo>(current.GetProperties(Declared)
                .Where(property => property.GetIndexParameters().Length == 0 && property.GetMethod?.IsPublic != true));
            foreach (var member in members.Where(member => !member.IsDefined(typeof(CompilerGeneratedAttribute))
                && !member.IsDefined(typeof(JsonIncludeAttribute)) && !member.IsDefined(typeof(JsonIgnoreAttribute))))
            {
                yield return member.Name;
            }
        }
    }

    // Whether the serializer writes of the type only what its declaration shows: no derived type, no open content and no converter but those of
    // the serializer itself, of Enumeration, which writes its code, and of typed ids, whose value is a Guid.
    private static bool IsDeclared(JsonTypeInfo info) =>
        info.PolymorphismOptions is null
        && info.Type != typeof(object) && info.Type != typeof(JsonElement) && info.Type != typeof(JsonDocument) && !info.Type.IsAssignableTo(typeof(JsonNode))
        && !(info.Kind == JsonTypeInfoKind.Object && info.Type.IsAbstract)
        && (IsKnown(info.Converter.GetType()) || info.Type.IsAssignableTo(typeof(ITypedId)));

    // From the attribute: for a nullable member the serializer wraps the converter in one of its own.
    private static bool HasOwnConverter(JsonPropertyInfo property) =>
        property.AttributeProvider?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: true).Cast<JsonConverterAttribute>()
            .Any(attribute => attribute.ConverterType is not { } converter || !IsKnown(converter)) == true;

    private static bool IsKnown(Type converter) =>
        converter.Assembly == typeof(JsonSerializer).Assembly || converter.Assembly == typeof(EnumerationJsonConverterFactory).Assembly;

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
