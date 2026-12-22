using System.Reflection;
using System.Runtime.CompilerServices;
using ArchUnitNET.Domain;
using YAF.Core.Ids;
using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;
using Assembly = System.Reflection.Assembly;

namespace YAF.Testing.Architecture;

/// <summary>
/// The rules of ADR-0048 ("Enforcement") about integration event contracts: a contract, and a type nested in one, carries no typed id, and
/// no type is both a job and a contract (owner's decision of 2026-12-21). A contract is a type that implements <c>IIntegrationEvent</c>,
/// also through a base class, found by the interface's name in the ArchUnitNET architecture, as <see cref="ShapeRules"/> finds its classes.
/// Each returns its violations as text, ordered by name.
/// </summary>
internal static class ContractRules
{
    private const string Contract = "YAF.Core.Messaging.IIntegrationEvent";
    private const string Job = "YAF.Application.Jobs.IJob";

    private const BindingFlags DeclaredInstance = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// No field or property of a contract, inherited ones included, or of a type nested in it, has a type that implements
    /// <see cref="ITypedId"/>, alone, as <see cref="Nullable{T}"/> or as a type argument. Only the contracts are loaded, with
    /// <see cref="System.Reflection"/>, from <paramref name="assemblies"/>, so that a typed id of an assembly not given, such as
    /// <c>UserId</c> of <c>YAF.Core</c>, is resolved as the runtime loads the contract. A contract that cannot be loaded or read is a
    /// violation, never skipped.
    /// </summary>
    public static IEnumerable<string> TypedIds(ArchUnitArchitecture architecture, IReadOnlyList<Assembly> assemblies) =>
        Implementing(architecture, Contract).SelectMany(contract => TypedIds(contract, assemblies)).Distinct().Order(StringComparer.Ordinal);

    /// <summary>No type implements both <c>IJob</c> and <c>IIntegrationEvent</c>: a job and a contract are separate types. Nothing is loaded.</summary>
    public static IEnumerable<string> JobsAndContracts(ArchUnitArchitecture architecture) =>
        Implementing(architecture, Contract)
            .Where(type => type.ImplementedInterfaces.Any(implemented => implemented.FullName == Job))
            .Select(type => $"{type.FullName} is both a job and an integration event contract: keep them separate types (ADR-0048).")
            .Order(StringComparer.Ordinal);

    private static IEnumerable<IType> Implementing(ArchUnitArchitecture architecture, string contract) =>
        architecture.Types.Where(type => type is Class or Struct && type.ImplementedInterfaces.Any(implemented => implemented.FullName == contract));

    private static IEnumerable<string> TypedIds(IType contract, IReadOnlyList<Assembly> assemblies)
    {
        try
        {
            // ArchUnitNET names a type as System.Reflection does, a nested one with a plus.
            var assembly = assemblies.FirstOrDefault(assembly => assembly.GetName().Name == contract.Assembly.Name)
                ?? throw new TypeLoadException(contract.FullName);
            return [.. Members(assembly.GetType(contract.FullName, throwOnError: true)!)];
        }
        catch (Exception exception) when (exception is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return [$"{contract.FullName} cannot be read: an integration event contract must load to be checked (ADR-0048)."];
        }
    }

    // The fields and properties of the type and its base types, then of the types nested in it; a compiler-generated backing field is left
    // to its property, and a compiler-generated nested type, such as the closure of a lambda or an iterator, is no part of the contract.
    private static IEnumerable<string> Members(Type type)
    {
        for (var declaring = type; declaring is not null; declaring = declaring.BaseType)
        {
            var fields = declaring.GetFields(DeclaredInstance).Where(field => !field.IsDefined(typeof(CompilerGeneratedAttribute)));
            foreach (var field in fields.Where(field => IsTypedId(field.FieldType)))
            {
                yield return Violation(type, field.Name);
            }

            foreach (var property in declaring.GetProperties(DeclaredInstance).Where(property => IsTypedId(property.PropertyType)))
            {
                yield return Violation(type, property.Name);
            }
        }

        var nested = type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).Where(inner => !inner.IsDefined(typeof(CompilerGeneratedAttribute)));
        foreach (var member in nested.SelectMany(Members))
        {
            yield return member;
        }
    }

    private static bool IsTypedId(Type type) =>
        typeof(ITypedId).IsAssignableFrom(type) || (type.HasElementType && IsTypedId(type.GetElementType()!)) || type.GetGenericArguments().Any(IsTypedId);

    private static string Violation(Type type, string member) =>
        $"{type.FullName}.{member} carries a typed id: an integration event contract carries plain ids (ADR-0048).";
}
