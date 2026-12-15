using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;
using YAF.Application.Processes;

namespace YAF.Application.Registration;

/// <summary>
/// Refuses to start when a registry lists a process manager and no <see cref="IProcessRouter"/> is registered (<c>04</c> §9, <c>10</c> §1):
/// the generated adapters call the router, which <c>AddYafJobs</c> registers. Names every such process manager.
/// </summary>
internal sealed class ProcessRouterStartupCheck(ApplicationRegistrations registrations, IServiceProviderIsService services) : IStartupCheck
{
    public string Name => "process-router";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var processManagers = registrations.Registries.SelectMany(registry => registry.ProcessManagers)
            .Select(registration => registration.ProcessType.FullName).Distinct().Order(StringComparer.Ordinal).ToList();
        return ValueTask.FromResult(processManagers.Count == 0 || services.IsService(typeof(IProcessRouter))
            ? StartupCheckResult.Ok()
            : StartupCheckResult.Failed($"Process managers {string.Join(", ", processManagers)} need an {nameof(IProcessRouter)}, and none is "
                + "registered; call AddYafJobs() in this host."));
    }
}
