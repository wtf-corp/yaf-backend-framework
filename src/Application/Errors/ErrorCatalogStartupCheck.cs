using Microsoft.Extensions.Hosting;

namespace YAF.Application.Errors;

/// <summary>
/// Refuses to start when two errors of the catalogue share a code, naming the types that declare it, because codes are unique per service
/// across its assemblies (<c>03</c> §2.1, §5 item 3). Reports every such code together.
/// </summary>
/// <remarks>
/// It checks in <see cref="StartingAsync"/>, which the host calls on every lifecycle service before it starts any hosted service, so that the
/// host fails before a hosted service registered earlier starts. <see cref="StartAsync"/> repeats the check for a caller that starts it as a
/// plain <see cref="IHostedService"/>.
/// </remarks>
internal sealed class ErrorCatalogStartupCheck(IErrorCatalogProvider catalog) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken) => Check();

    public Task StartAsync(CancellationToken cancellationToken) => Check();

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private Task Check()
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
