using System.Reflection;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Refuses to start when a context reaches a data class with protected fields that is marked <see cref="SharedAcrossTenantsAttribute"/>,
/// naming each such class: the associated data of a protected value holds the row's tenant (<c>05</c> §6), and a shared row has none
/// (<c>05</c> §4), so the class could not be saved. It fails closed at startup (<c>09</c> §1 S2) instead of at the first save. A class that
/// declares <see cref="SharedAcrossTenantsAttribute.ProtectedData"/> passes, in every environment, when all its protected fields use the key
/// ring (plan 0024, Q7 (a)); a field protected with a data subject's key still fails it, since that key belongs to a tenant. It also refuses
/// each aggregate data class whose graph has classes with protected fields that declare <see cref="SharedAcrossTenantsAttribute.ProtectedData"/>
/// differently from it, naming the aggregate's class and each such class with the remedy for its shape (plan 0025, deviation 1): the repository
/// seals the whole graph under the aggregate's tenant, the read-model helpers and re-encryption each class under its own declaration.
/// </summary>
/// <remarks>
/// <see cref="ProtectionRegistration"/> registers it only for a context that reaches a shared class with protected fields or a disagreeing
/// graph.
/// </remarks>
internal sealed class ProtectedDataStartupCheck(
    IReadOnlyList<Type> sharedClasses,
    IReadOnlyDictionary<Type, IReadOnlyList<Type>> disagreeingGraphs) : IStartupCheck
{
    public string Name => "protected-data";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var undeclared = Names(sharedClasses.Where(type => !type.GetCustomAttribute<SharedAcrossTenantsAttribute>()!.ProtectedData));
        var subjectKeyed = Names(sharedClasses.Where(type => type.GetCustomAttribute<SharedAcrossTenantsAttribute>()!.ProtectedData
            && ((IProtectedData)Activator.CreateInstance(type, nonPublic: true)!).ProtectedFields
                .Any(field => field.Protection == FieldProtection.SubjectKey)));
        var problems = new List<string>();
        if (undeclared.Count > 0)
        {
            problems.Add($"These data classes have protected fields and are marked [{nameof(SharedAcrossTenantsAttribute)}]: "
                + string.Join(", ", undeclared) + ". But protected data needs a tenant: remove the marker, store the fields in a tenant-owned "
                + $"class, or, when all of them use the key ring, declare {nameof(SharedAcrossTenantsAttribute.ProtectedData)} = true.");
        }

        if (subjectKeyed.Count > 0)
        {
            problems.Add($"These data classes are marked [{nameof(SharedAcrossTenantsAttribute)}] with "
                + $"{nameof(SharedAcrossTenantsAttribute.ProtectedData)} = true: " + string.Join(", ", subjectKeyed) + ". But they have fields "
                + "protected with a data subject's key, which belongs to a tenant: store those fields in a tenant-owned class.");
        }

        foreach (var (aggregate, classes) in disagreeingGraphs.OrderBy(graph => graph.Key.FullName, StringComparer.Ordinal))
        {
            problems.Add(Disagreement(aggregate, classes));
        }

        return ValueTask.FromResult(problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems)));
    }

    // The remedy depends on the shape: a declaring child of a tenant-owned aggregate has the aggregate's tenant; a shared aggregate without
    // the declaration has no tenant to give its declaring child; a tenant-owned class is never declared shared.
    private static string Disagreement(Type aggregate, IReadOnlyList<Type> classes)
    {
        var marker = $"[{nameof(SharedAcrossTenantsAttribute)}] with {nameof(SharedAcrossTenantsAttribute.ProtectedData)} = true";
        var declares = aggregate.GetCustomAttribute<SharedAcrossTenantsAttribute>()?.ProtectedData;
        var remedies = classes.OrderBy(type => type.FullName, StringComparer.Ordinal).Select(type => type.FullName + (declares switch
        {
            null => " declares it: drop its declaration, since a child of a tenant-owned aggregate has the aggregate's tenant",
            false => $" declares it: declare it on {aggregate.FullName} too",
            true when typeof(ITenantOwnedMemento).IsAssignableFrom(type) => $" is tenant-owned ({nameof(ITenantOwnedMemento)}): move its "
                + $"protected fields out of the graph of {aggregate.FullName}, or drop the declaration of {aggregate.FullName}; never declare a "
                + "tenant-owned class shared",
            true => $" does not declare it: declare it on that class too, or drop the declaration of {aggregate.FullName}",
        }));
        return $"The data classes with protected fields in the graph of the aggregate data class {aggregate.FullName} must declare {marker} "
            + $"exactly when {aggregate.FullName} does, and it {(declares == true ? "does" : "does not")}: "
            + string.Join("; ", remedies) + ".";
    }

    private static List<string?> Names(IEnumerable<Type> types)
        => [.. types.Select(type => type.FullName).Order(StringComparer.Ordinal)];
}
