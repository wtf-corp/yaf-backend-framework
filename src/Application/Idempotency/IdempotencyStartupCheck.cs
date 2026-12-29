using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain;

namespace YAF.Application.Idempotency;

/// <summary>
/// Refuses to start when a declared request marked <see cref="IdempotentAttribute"/> has no <see cref="IIdempotencyStore"/> registered, is
/// also marked <see cref="NoTransactionAttribute"/>, or has a result whose stored form cannot be judged or kept (<c>04</c> §6): content
/// classified personal, sensitive personal or secret while no <see cref="IKeyRing"/> is registered, as such a result is stored encrypted under
/// the ring of purpose <c>idempotency</c> (<c>09</c> §6), which <see cref="YafApplicationBuilder"/> records with <c>AddYafKeyPurpose</c> so
/// that the key ring's own check requires its key; content written by its runtime type or by a custom converter; or a member that cannot be
/// read back. Reports every such request together.
/// </summary>
internal sealed class IdempotencyStartupCheck(ApplicationRegistrations registrations, IServiceProviderIsService services) : IStartupCheck
{
    // Lowest first; a result's classification is the highest in the graph the serializer writes.
    private static readonly string[] s_order =
        [YafTaxonomy.Public.Value, YafTaxonomy.Internal.Value, YafTaxonomy.Personal.Value, YafTaxonomy.SensitivePersonal.Value, YafTaxonomy.Secret.Value];

    public string Name => "idempotency";

    /// <summary>Gets the options with which the request is hashed and the result stored: camelCase, enums as strings.</summary>
    internal static JsonSerializerOptions Json { get; } = CreateJson();

    /// <summary>The highest classification in the stored form of <paramref name="valueType"/>, such as <c>Public</c>; <c>Public</c> for no value.</summary>
    internal static string HighestClassification(Type? valueType) => s_order[valueType is null ? 0 : Read(valueType).Rank];

    /// <summary>Whether a result of <paramref name="classification"/> is stored encrypted: personal, sensitive personal or secret.</summary>
    internal static bool IsProtected(string classification) =>
        Array.IndexOf(s_order, classification) >= Array.IndexOf(s_order, YafTaxonomy.Personal.Value);

    /// <summary>Whether <paramref name="request"/> is <see cref="IdempotentAttribute"/> and its result is stored encrypted.</summary>
    internal static bool NeedsProtection(Type request) =>
        request.IsDefined(typeof(IdempotentAttribute), inherit: false) && ValueType(request) is { } value && IsProtected(HighestClassification(value));

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var idempotent = registrations.Registries.SelectMany(registry => registry.DeclaredRequests).Distinct()
            .Where(request => request.IsDefined(typeof(IdempotentAttribute), inherit: false))
            .OrderBy(request => request.FullName, StringComparer.Ordinal)
            .ToList();
        var problems = new List<string>();
        if (idempotent.Count > 0 && !services.IsService(typeof(IIdempotencyStore)))
        {
            problems.Add($"Requests {string.Join(", ", idempotent.Select(request => request.FullName))} are [Idempotent] and no "
                + $"{nameof(IIdempotencyStore)} is registered; call AddYafIdempotency() in this host.");
        }

        problems.AddRange(idempotent.Where(request => request.IsDefined(typeof(NoTransactionAttribute), inherit: false))
            .Select(request => $"Request {request.FullName} is both [Idempotent] and [NoTransaction]: the key is claimed and the result stored in "
                + "the command's transaction. Remove one of the two markers."));
        var hasKeyRing = services.IsService(typeof(IKeyRing));
        foreach (var request in idempotent)
        {
            if (ValueType(request) is not { } value)
            {
                continue;
            }

            var (rank, undeclared, lost) = Read(value);
            if (IsProtected(s_order[rank]) && !hasKeyRing)
            {
                problems.Add($"Request {request.FullName} is [Idempotent] and its result holds content classified personal, sensitive personal "
                    + $"or secret, so the result is stored encrypted under the key ring of purpose {KeyPurposes.Idempotency} and no "
                    + $"{nameof(IKeyRing)} is registered; call AddYafEncryption() in this host.");
            }

            if (undeclared.Count > 0)
            {
                problems.Add($"Request {request.FullName} is [Idempotent] and its result writes content that its declaration does not show at "
                    + $"{string.Join(", ", undeclared)}: a derived type, object, an interface or abstract type, extension data or a custom "
                    + "converter. Declare concrete types.");
            }

            if (lost.Count > 0)
            {
                problems.Add($"Request {request.FullName} is [Idempotent] and its result has members that cannot be read back at "
                    + $"{string.Join(", ", lost)}: give each a setter or a constructor parameter.");
            }
        }

        return ValueTask.FromResult(problems.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems)));
    }

    // The T of the request's Result<T>; null for a Result.
    private static Type? ValueType(Type request) => request.GetInterfaces()
        .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<>))
        .Select(contract => contract.GetGenericArguments()[0])
        .Where(result => result.IsGenericType && result.GetGenericTypeDefinition() == typeof(Result<>))
        .Select(result => result.GetGenericArguments()[0])
        .FirstOrDefault();

    // Walks the type as the serializer writes it, each type once: its own classification and that of each written member, its derived types,
    // base interfaces, members, keys and elements. Collects the highest rank in s_order, the paths whose stored form the declaration does not
    // show (fail closed), and the members that are written but cannot be read back.
    private static (int Rank, List<string> Undeclared, List<string> Lost) Read(Type root)
    {
        var walk = new ResultWalk();
        walk.Visit(root, root.Name);
        return (walk.Rank, walk.Undeclared, walk.Lost);
    }

    // The state of one Read, in a class rather than a recursive local function: CA1508 analyses a local function's calls interprocedurally,
    // which on this recursion takes minutes of the build (#2235).
    private sealed class ResultWalk
    {
        private readonly HashSet<Type> _visited = [];

        public int Rank { get; private set; }

        public List<string> Undeclared { get; } = [];

        public List<string> Lost { get; } = [];

        public void Visit(Type type, string path)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!_visited.Add(type))
            {
                return;
            }

            Rank = Math.Max(Rank, OwnRank(type));
            foreach (var contract in type.IsInterface ? type.GetInterfaces() : [])
            {
                Visit(contract, path);
            }

            // Metadata the serializer refuses to build, such as an abstract derived type, cannot be judged either.
            JsonTypeInfo info;
            try
            {
                info = Json.GetTypeInfo(type);
            }
            catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Undeclared.Add(path);
                return;
            }

            if (!IsDeclared(info))
            {
                Undeclared.Add(path);
            }

            foreach (var derived in info.PolymorphismOptions?.DerivedTypes ?? [])
            {
                Visit(derived.DerivedType, path);
            }

            foreach (var property in info.Properties.Where(property => property.Get is not null))
            {
                var member = $"{path}.{(property.AttributeProvider as MemberInfo)?.Name ?? property.Name}";
                Rank = Math.Max(Rank, Math.Max(OwnRank(property.AttributeProvider), OwnRank(property.AssociatedParameter?.AttributeProvider)));
                if (property.IsExtensionData || HasOwnConverter(property))
                {
                    Undeclared.Add(member);
                }
                else if (property is { Set: null, AssociatedParameter: null })
                {
                    Lost.Add(member);
                }

                Visit(property.PropertyType, member);
            }

            foreach (var part in new[] { info.KeyType, info.ElementType }.OfType<Type>())
            {
                Visit(part, path);
            }
        }
    }

    // Whether the serializer writes of the type only what its declaration shows: no derived type, no open content, no abstract type or
    // interface, and no converter but those of the serializer itself, of Enumeration, which writes its code, and of typed ids.
    private static bool IsDeclared(JsonTypeInfo info) =>
        info.PolymorphismOptions is null
        && info.Type != typeof(object) && info.Type != typeof(JsonElement) && info.Type != typeof(JsonDocument) && !info.Type.IsAssignableTo(typeof(JsonNode))
        && !(info.Kind == JsonTypeInfoKind.Object && info.Type.IsAbstract)
        && (IsKnown(info.Converter.GetType()) || info.Type.IsAssignableTo(typeof(ITypedId)));

    private static bool HasOwnConverter(JsonPropertyInfo property) =>
        property.AttributeProvider?.GetCustomAttributes(typeof(JsonConverterAttribute), inherit: true).Cast<JsonConverterAttribute>()
            .Any(attribute => attribute.ConverterType is not { } converter || !IsKnown(converter)) == true;

    private static bool IsKnown(Type converter) =>
        converter.Assembly == typeof(JsonSerializer).Assembly || converter.Assembly == typeof(EnumerationJsonConverterFactory).Assembly;

    private static int OwnRank(ICustomAttributeProvider? member) => member is null ? 0 : member
        .GetCustomAttributes(typeof(DataClassificationAttribute), inherit: true)
        .Cast<DataClassificationAttribute>()
        .Where(attribute => attribute.Classification.TaxonomyName == YafTaxonomy.Name)
        .Select(attribute => Array.IndexOf(s_order, attribute.Classification.Value))
        .DefaultIfEmpty(0)
        .Max();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            Converters = { new JsonStringEnumConverter() },
        };
        options.MakeReadOnly();
        return options;
    }
}
