using Microsoft.Extensions.Hosting;

namespace YAF.Application.Errors;

/// <summary>
/// Refuses to start when two errors of the catalogue share a code, naming the types that declare it, because codes are unique per service
/// across its assemblies (<c>03</c> §2.1, §5 item 3). Reports every such code together.
/// </summary>
internal sealed class ErrorCatalogStartupCheck(IErrorCatalogProvider catalog) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var problems = catalog.Errors
            .GroupBy(entry => entry.Descriptor.Code, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"Error code {group.Key} is declared by more than one type: "
                + string.Join(", ", group.Select(entry => entry.DeclaringType).Order(StringComparer.Ordinal))
                + ". Give one of them an [ErrorCode] with a code of its own.")
            .Order(StringComparer.Ordinal)
            .ToList();
        return problems.Count == 0
            ? Task.CompletedTask
            : throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
