using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;

namespace YAF.Application.Errors;

/// <summary>
/// Refuses to start when two errors of the catalogue share a code, naming the types that declare it, because codes are unique per service
/// across its assemblies (<c>03</c> §2.1, §5 item 3). Reports every such code together.
/// </summary>
/// <remarks>
/// It runs with every other <see cref="IStartupCheck"/> before any hosted service starts, so that the host fails before a hosted service
/// registered earlier starts and reports every failed check together (<c>10</c> §1 rule 3). It resolves the catalogue when it runs, so that
/// a catalogue that cannot be built (an assembly naming a type that is no error registry) is reported with the other failures.
/// </remarks>
internal sealed class ErrorCatalogStartupCheck(IServiceProvider services) : IStartupCheck
{
    public string Name => "error-catalog";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(Check());

    private StartupCheckResult Check()
    {
        var problems = services.GetRequiredService<IErrorCatalogProvider>().Errors
            .GroupBy(entry => entry.Descriptor.Code, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"Error code {group.Key} is declared by more than one type: "
                + string.Join(", ", group.Select(entry => entry.DeclaringType).Order(StringComparer.Ordinal))
                + ". Give one of them an [ErrorCode] with a code of its own.")
            .Order(StringComparer.Ordinal)
            .ToList();
        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems));
    }
}
