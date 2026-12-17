using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Configuration;
using YAF.Application.Processes;
using YAF.Application.Registration;
using YAF.Core.Messaging;
using YAF.Domain.Events;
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

// Fails the start on a process manager this host cannot run (04 §9; plan 0032, Q8): one whose name is over the bound of the actor columns or is
// another's, which would share its stored processes, one with a message that is neither a domain nor an integration event, which no adapter
// delivers, one whose state has a classified member, which no retention or erasure covers before M10 and M12, a member whose content that
// check cannot see, or one that would be lost between two messages, and any in a host without a state store. A migrator handles no message and
// needs no store.
file sealed class ProcessManagerStartupCheck(ProcessRegistry registry, IServiceProviderIsService services, bool migrator) : IStartupCheck
{
    public string Name => "process-managers";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        var failures = new List<string>();
        foreach (var shared in registry.Processes.GroupBy(process => process.Name, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            failures.Add($"Process managers {string.Join(", ", shared.Select(process => process.ProcessType))} have one consumer name, {shared.Key}, "
                + "and would read and overwrite each other's state: give each its own with [Consumer(name)].");
        }

        foreach (var process in registry.Processes)
        {
            if (process.Name.Length > IntegrationEventRegistry.MaxConsumerNameLength)
            {
                failures.Add($"The consumer name of process manager {process.ProcessType} has {process.Name.Length} characters, and at most "
                    + $"{IntegrationEventRegistry.MaxConsumerNameLength} are allowed: give the class a shorter one with [Consumer(name)].");
            }

            // The generated adapter delivers domain and integration events only; any other message is listed and never handled.
            var undelivered = process.MessageTypes
                .Where(type => !type.IsAssignableTo(typeof(IDomainEvent)) && !type.IsAssignableTo(typeof(IIntegrationEvent))).ToList();
            if (undelivered.Count > 0)
            {
                failures.Add($"Process manager {process.ProcessType} handles messages that are neither a domain event nor an integration event, "
                    + $"{string.Join(", ", undelivered)}, and no handler would receive them: make each an IDomainEvent or an IIntegrationEvent.");
            }

            if (ProcessRegistry.ClassifiedMember(process.StateType) is { } member)
            {
                failures.Add($"The state of process manager {process.ProcessType} has a classified member, {member}: keep an id and read the value in the handler.");
            }

            var (undeclared, lost, unwritten) = ProcessStateAccess.RefusedMembers(process.StateType);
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

            if (unwritten.Count > 0)
            {
                failures.Add($"The state of process manager {process.ProcessType} has members that are not stored and would be empty with each message, "
                    + $"{string.Join(", ", unwritten)}: give each [JsonInclude] or make it public, or [JsonIgnore] when a public member stores it.");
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
