using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Entry = YAF.Analyzers.Handlers.HandlerRegistryGenerator.Entry;
using Kind = YAF.Analyzers.Handlers.HandlerRegistryGenerator.Kind;

namespace YAF.Analyzers.Handlers;

/// <summary>
/// The part of <see cref="HandlerRegistryGenerator"/> that wires process managers (04 §9): finds them, lists each with its messages and
/// timeouts as a <c>ProcessManagerRegistration</c>, and emits one internal sealed adapter class per process manager, which implements
/// <c>IDomainEventHandler&lt;T&gt;</c> for every domain event and <c>IIntegrationEventHandler&lt;T&gt;</c> for every integration event the
/// process manager starts with or handles, and only forwards each to <c>IProcessRouter</c>. The registry registers the adapter as any
/// handler: as a domain event handler, and as an integration event handler listed once per event type under the process's one consumer
/// name, <c>process:</c> and the namespace-qualified type name, or the name in the class's own <c>[Consumer]</c>. That name is the inbox key,
/// so renaming or moving the class changes it. Timeouts need no adapter: they arrive as jobs, through the registration.
/// </summary>
internal static class ProcessManagerEmitter
{
    private const string Result = "global::System.Threading.Tasks.ValueTask<global::YAF.Core.Results.Result>";

    /// <summary>The state type when <paramref name="type"/> derives from <c>ProcessManager&lt;TState&gt;</c>; otherwise <see langword="null"/>.</summary>
    public static ITypeSymbol? StateOf(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ContainingNamespace?.ToDisplayString() + "." + current.MetadataName == "YAF.Application.Processes.ProcessManager`1")
            {
                return current.TypeArguments[0];
            }
        }

        return null;
    }

    /// <summary>The entry of the process manager and one per message or timeout type it implements a handler interface for.</summary>
    public static IEnumerable<Entry> Entries(INamedTypeSymbol type, string name, string state, string? consumer, SymbolDisplayFormat format)
    {
        yield return new Entry(Kind.Process, name, state, consumer ?? "process:" + type.ToDisplayString(), 0);
        foreach (var contract in type.AllInterfaces)
        {
            var kind = (contract.ContainingNamespace.ToDisplayString() + "." + contract.MetadataName) switch
            {
                "YAF.Application.Processes.IStartedBy`1" => Kind.ProcessStart,
                "YAF.Application.Processes.IHandles`1" => Kind.ProcessMessage,
                "YAF.Application.Processes.IHandlesTimeout`1" => Kind.ProcessTimeout,
                _ => (Kind?)null,
            };
            if (kind is not null)
            {
                var message = contract.TypeArguments[0];
                yield return new Entry(kind.Value, name, message.ToDisplayString(format), MessageKind(message), HandlerRegistryGenerator.Depth(message));
            }
        }
    }

    /// <summary>The adapters' registrations, as a hand-written domain or integration event handler of the same event would have them.</summary>
    public static IEnumerable<Entry> AdapterEntries(List<Entry> entries)
    {
        var consumers = entries.Where(entry => entry.Kind == Kind.Process).ToDictionary(entry => entry.Type, entry => entry.Result!);
        foreach (var message in entries.Where(entry => entry.Kind is Kind.ProcessStart or Kind.ProcessMessage))
        {
            if (message.Result == "domain")
            {
                yield return new Entry(Kind.Event, AdapterName(message.Type), message.Target, null, message.Depth);
            }
            else if (message.Result == "integration")
            {
                yield return new Entry(Kind.IntegrationEvent, AdapterName(message.Type), message.Target, consumers[message.Type], 0);
            }
        }
    }

    /// <summary>The <c>ProcessManagerRegistration</c> of every process manager, comma separated.</summary>
    public static string Registrations(List<Entry> entries) => string.Join(", ", entries.Where(entry => entry.Kind == Kind.Process).Select(process =>
        $"global::YAF.Application.Registration.ProcessManagerRegistration.Create<{process.Type}, {process.Target}>({SymbolDisplay.FormatLiteral(process.Result!, quote: true)})"
        + string.Concat(Messages(entries, process.Type).Select(message => message.Kind switch
        {
            Kind.ProcessStart => $".StartedBy<{message.Target}>()",
            Kind.ProcessMessage => $".Handles<{message.Target}>()",
            _ => $".HandlesTimeout<{message.Target}>()",
        }))));

    /// <summary>The process managers whose messages include one that is neither a domain event nor an integration event.</summary>
    public static List<string> Undeliverable(List<Entry> entries) => entries
        .Where(entry => entry.Kind is Kind.ProcessStart or Kind.ProcessMessage && entry.Result is null)
        .Select(entry => entry.Type.Substring("global::".Length)).Distinct().ToList();

    /// <summary>The adapter class of every process manager that has a domain or integration event to receive.</summary>
    public static string Adapters(List<Entry> entries)
    {
        var source = new StringBuilder();
        foreach (var process in entries.Where(entry => entry.Kind == Kind.Process))
        {
            var messages = Messages(entries, process.Type).Where(entry => entry.Kind != Kind.ProcessTimeout && entry.Result is not null).ToList();
            if (messages.Count == 0)
            {
                continue;
            }

            var adapter = AdapterName(process.Type).Substring("global::".Length);
            var dot = adapter.LastIndexOf('.');
            source.Append("namespace ").AppendLine(adapter.Substring(0, dot)).AppendLine("{")
                .Append("    internal sealed class ").Append(adapter.Substring(dot + 1)).Append(" : ")
                .AppendLine(string.Join(", ", messages.Select(message => message.Result == "domain"
                    ? $"global::YAF.Application.IDomainEventHandler<{message.Target}>"
                    : $"global::YAF.Application.Messaging.IIntegrationEventHandler<{message.Target}>")))
                .AppendLine("    {")
                .AppendLine("        private readonly global::YAF.Application.Processes.IProcessRouter _router;")
                .AppendLine()
                .Append("        public ").Append(adapter.Substring(dot + 1))
                .AppendLine("(global::YAF.Application.Processes.IProcessRouter router) => _router = router;");
            foreach (var message in messages)
            {
                source.AppendLine().Append("        ").Append(Result).Append(' ').Append(message.Result == "domain"
                        ? $"global::YAF.Application.IDomainEventHandler<{message.Target}>.HandleAsync({message.Target} message, "
                        : $"global::YAF.Application.Messaging.IIntegrationEventHandler<{message.Target}>.HandleAsync({message.Target} message, global::YAF.Application.Messaging.MessageContext context, ")
                    .Append("global::System.Threading.CancellationToken ct) => _router.RouteAsync<").Append(process.Type).Append(", ")
                    .Append(message.Target).AppendLine(">(message, ct);");
            }

            source.AppendLine("    }").AppendLine("}").AppendLine();
        }

        return source.ToString();
    }

    private static IEnumerable<Entry> Messages(List<Entry> entries, string process) =>
        entries.Where(entry => entry.Type == process && entry.Kind is Kind.ProcessStart or Kind.ProcessMessage or Kind.ProcessTimeout);

    // The adapter of global::A.B.Process is global::YAF.Generated.Processes.A.B.ProcessAdapter: a type's path, unlike its simple name, is
    // unique, and no namespace has the full name of a type.
    private static string AdapterName(string process)
    {
        var path = process.Substring("global::".Length);
        var dot = path.LastIndexOf('.');
        return "global::YAF.Generated.Processes." + path.Substring(0, dot + 1) + path.Substring(dot + 1).TrimStart('@') + "Adapter";
    }

    private static string? MessageKind(ITypeSymbol message) =>
        message.AllInterfaces.Select(contract => contract.ToDisplayString()).ToList() switch
        {
            var contracts when contracts.Contains("YAF.Domain.Events.IDomainEvent") => "domain",
            var contracts when contracts.Contains("YAF.Core.Messaging.IIntegrationEvent") => "integration",
            _ => null,
        };
}
