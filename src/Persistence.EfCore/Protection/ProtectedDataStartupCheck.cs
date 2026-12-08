using YAF.Application.Configuration;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Refuses to start when a context reaches a data class with protected fields that is marked <see cref="SharedAcrossTenantsAttribute"/>,
/// naming each such class: the associated data of a protected value holds the row's tenant (<c>05</c> §6), and a shared row has none
/// (<c>05</c> §4), so the class could not be saved. It fails closed at startup (<c>09</c> §1 S2) instead of at the first save.
/// </summary>
/// <remarks><see cref="ProtectionRegistration"/> registers it only for a context that reaches such a class, so it always fails.</remarks>
internal sealed class ProtectedDataStartupCheck(IReadOnlyList<Type> sharedClasses) : IStartupCheck
{
    public string Name => "protected-data";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
        => ValueTask.FromResult(StartupCheckResult.Failed(
            $"These data classes have protected fields and are marked [{nameof(SharedAcrossTenantsAttribute)}]: "
            + string.Join(", ", sharedClasses.Select(type => type.FullName).Order(StringComparer.Ordinal))
            + ". But protected data needs a tenant: remove the marker, or store the fields in a tenant-owned class."));
}
