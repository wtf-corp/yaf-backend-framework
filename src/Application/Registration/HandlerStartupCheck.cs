using YAF.Application.Configuration;

namespace YAF.Application.Registration;

/// <summary>
/// Refuses to start when a request type is handled by more than one registry, or declared by a registry and handled by none (<c>04</c> §5
/// item 1). Reports every such request together.
/// </summary>
/// <remarks>
/// It runs with every other <see cref="IStartupCheck"/> before any hosted service starts, so that the host fails before a hosted service
/// registered earlier starts and reports every failed check together (<c>10</c> §1 rule 3).
/// </remarks>
internal sealed class HandlerStartupCheck(ApplicationRegistrations registrations) : IStartupCheck
{
    public string Name => "handlers";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(Check());

    private StartupCheckResult Check()
    {
        var handledBy = registrations.Registries
            .SelectMany(registry => registry.HandledRequests.Distinct().Select(request => (Request: request, Registry: registry)))
            .ToLookup(entry => entry.Request, entry => entry.Registry);

        var duplicates = handledBy
            .Where(group => group.Count() > 1)
            .Select(group => $"Request {group.Key.FullName} is handled by more than one handler registry: "
                + string.Join(", ", group.Select(registry => registry.GetType().AssemblyQualifiedName)) + ".");

        var missing = registrations.Registries
            .SelectMany(registry => registry.DeclaredRequests)
            .Distinct()
            .Where(request => !handledBy.Contains(request))
            .Select(request => $"Request {request.FullName} has no handler in any registered handler registry; "
                + "call AddHandlersFrom<TMarker>() for the assembly that handles it.");

        var problems = duplicates.Concat(missing).Order(StringComparer.Ordinal).ToList();
        return problems.Count == 0
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed(string.Join(Environment.NewLine, problems));
    }
}
