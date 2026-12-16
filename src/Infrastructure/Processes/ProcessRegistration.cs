using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Configuration;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Infrastructure.Messaging;

namespace YAF.Infrastructure.Processes;

// What AddYafJobs registers for process managers, once per host, also when it has none (plan 0032, T33): the router, the registry and its check.
internal static class ProcessRegistration
{
    internal static void Add(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ProcessRegistry)))
        {
            return;
        }

        services.AddSingleton(provider => new ProcessRegistry(
            provider.GetService<ApplicationRegistrations>()?.Registries.SelectMany(registry => registry.ProcessManagers) ?? []));

        // A factory, so that a host without a process manager, and so without a store, still passes validation on build.
        services.TryAddScoped<IProcessRouter>(provider => ActivatorUtilities.CreateInstance<ProcessRouter>(provider));
        services.AddSingleton<IStartupCheck>(provider => new ProcessManagerStartupCheck(
            provider.GetRequiredService<ProcessRegistry>(), provider.GetRequiredService<IServiceProviderIsService>(), MigratorHost.IsMigrator(services)));
    }
}

// Fails the start on a process manager this host cannot run (04 §9; plan 0032, Q8): one whose name is over the bound of the actor columns, one
// whose state has a classified member, which no retention or erasure covers before M10 and M12, a member whose content that check cannot see, or
// one that would be lost between two messages, and any in a host without a state store. A migrator handles no message and needs no store.
file sealed class ProcessManagerStartupCheck(ProcessRegistry registry, IServiceProviderIsService services, bool migrator) : IStartupCheck
{
    // With "system:consumer:" it fills the 200 characters of the actor columns (06 §4).
    private const int MaxNameLength = 184;

    public string Name => "process-managers";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var failures = new List<string>();
        foreach (var process in registry.Processes)
        {
            if (process.Name.Length > MaxNameLength)
            {
                failures.Add($"The consumer name of process manager {process.ProcessType} has {process.Name.Length} characters, and at most "
                    + $"{MaxNameLength} are allowed: give the class a shorter one with [Consumer(name)].");
            }

            if (ProcessRegistry.ClassifiedMember(process.StateType) is { } member)
            {
                failures.Add($"The state of process manager {process.ProcessType} has a classified member, {member}: keep an id and read the value in the handler.");
            }

            var (undeclared, lost) = ProcessStateAccess.RefusedMembers(process.StateType);
            if (undeclared.Count > 0)
            {
                failures.Add($"The state of process manager {process.ProcessType} has members whose stored content their declaration does not show, "
                    + $"{string.Join(", ", undeclared)}: give each a concrete type without derived types, extension data or a [JsonConverter] of its own.");
            }

            if (lost.Count > 0)
            {
                failures.Add($"The state of process manager {process.ProcessType} has members that are stored and cannot be read back, "
                    + $"{string.Join(", ", lost)}: give each a public setter, or [JsonIgnore] when it is computed.");
            }
        }

        if (!migrator && registry.Processes.Any() && !services.IsService(typeof(IProcessStateStore)))
        {
            failures.Add($"Process managers {string.Join(", ", registry.Processes.Select(process => process.ProcessType))} need an "
                + $"{nameof(IProcessStateStore)}, and none is registered: call UseProcessState<TContext>() in AddYafJobs with the unit-of-work context.");
        }

        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
