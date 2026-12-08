using System.Reflection;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Refuses to start when a context reaches a data class with protected fields that is marked <see cref="SharedAcrossTenantsAttribute"/>,
/// naming each such class: the associated data of a protected value holds the row's tenant (<c>05</c> §6), and a shared row has none
/// (<c>05</c> §4), so the class could not be saved. It fails closed at startup (<c>09</c> §1 S2) instead of at the first save. A class that
/// declares <see cref="SharedAcrossTenantsAttribute.ProtectedData"/> passes, in every environment, when all its protected fields use the key
/// ring (plan 0024, Q7 (a)); a field protected with a data subject's key still fails it, since that key belongs to a tenant.
/// </summary>
/// <remarks><see cref="ProtectionRegistration"/> registers it only for a context that reaches a shared class with protected fields.</remarks>
internal sealed class ProtectedDataStartupCheck(IReadOnlyList<Type> sharedClasses) : IStartupCheck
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

        return ValueTask.FromResult(problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems)));
    }

    private static List<string?> Names(IEnumerable<Type> types)
        => [.. types.Select(type => type.FullName).Order(StringComparer.Ordinal)];
}
