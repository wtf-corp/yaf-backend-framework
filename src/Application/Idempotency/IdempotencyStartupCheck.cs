using System.Reflection;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace YAF.Application.Idempotency;

/// <summary>
/// Refuses to start when a declared request marked <see cref="IdempotentAttribute"/> has no <see cref="IIdempotencyStore"/> registered, is
/// also marked <see cref="NoTransactionAttribute"/>, or has a result type with a member classified personal, sensitive personal or secret,
/// which is stored only once it can be encrypted (<c>04</c> §6). Reports every such request together.
/// </summary>
internal sealed class IdempotencyStartupCheck(ApplicationRegistrations registrations, IServiceProviderIsService services) : IStartupCheck
{
    // Lowest first; a result's classification is the highest of its members'.
    private static readonly string[] s_order =
        [YafTaxonomy.Public.Value, YafTaxonomy.Internal.Value, YafTaxonomy.Personal.Value, YafTaxonomy.SensitivePersonal.Value, YafTaxonomy.Secret.Value];

    public string Name => "idempotency";

    /// <summary>The highest classification of the members of <paramref name="valueType"/>, such as <c>Public</c>; <c>Public</c> for no value.</summary>
    internal static string HighestClassification(Type? valueType) => s_order[valueType is null ? 0 : Rank(valueType)];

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
        problems.AddRange(idempotent.Where(request => ValueType(request) is { } value && Rank(value) >= Array.IndexOf(s_order, YafTaxonomy.Personal.Value))
            .Select(request => $"Request {request.FullName} is [Idempotent] and its result type has a member classified personal, sensitive "
                + "personal or secret, which the idempotency store cannot keep yet. Leave such members out of the result."));
        return ValueTask.FromResult(problems.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems)));
    }

    // The T of the request's Result<T>; null for a Result.
    private static Type? ValueType(Type request) => request.GetInterfaces()
        .Where(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IRequest<>))
        .Select(contract => contract.GetGenericArguments()[0])
        .Where(result => result.IsGenericType && result.GetGenericTypeDefinition() == typeof(Result<>))
        .Select(result => result.GetGenericArguments()[0])
        .FirstOrDefault();

    // The highest rank in s_order in the graph the serializer writes: the type's own classification, its generic arguments, element and base
    // types, and its properties, fields and constructor parameters (a positional record's) with their types, each type read once.
    private static int Rank(Type type) => Rank(type, []);

    private static int Rank(Type type, HashSet<Type> visited)
    {
        if (!visited.Add(type))
        {
            return 0;
        }

        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var isFramework = type.Namespace is { } name && (name == "System" || name.StartsWith("System.", StringComparison.Ordinal));
        var members = isFramework ? [] : type.GetProperties(Instance).Select(property => ((ICustomAttributeProvider)property, property.PropertyType))
            .Concat(type.GetFields(Instance).Select(field => ((ICustomAttributeProvider)field, field.FieldType)))
            .Concat(type.GetConstructors(Instance).SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => ((ICustomAttributeProvider)parameter, parameter.ParameterType)))
            .ToList();
        var parts = type.GetGenericArguments().Append(type.GetElementType()).Append(isFramework ? null : type.BaseType).OfType<Type>();
        return members.Select(member => Math.Max(OwnRank(member.Item1), Rank(member.Item2, visited)))
            .Concat(parts.Select(part => Rank(part, visited)))
            .Append(OwnRank(type))
            .Max();
    }

    private static int OwnRank(ICustomAttributeProvider member) => member.GetCustomAttributes(typeof(DataClassificationAttribute), inherit: true)
        .Cast<DataClassificationAttribute>()
        .Where(attribute => attribute.Classification.TaxonomyName == YafTaxonomy.Name)
        .Select(attribute => Array.IndexOf(s_order, attribute.Classification.Value))
        .DefaultIfEmpty(0)
        .Max();
}
