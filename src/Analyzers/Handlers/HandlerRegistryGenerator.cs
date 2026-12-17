using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace YAF.Analyzers.Handlers;

/// <summary>
/// Emits, in a compilation that declares a request or has a handler or validator, the assembly's <c>[assembly: YafHandlers(…)]</c> and
/// the file-local <c>YAF.Generated.YafHandlerRegistry</c> it names (04 §2, §5): the declared and the handled request types, the
/// registration of every request handler, stream query handler, domain event handler and validator as a scoped service, and a switch on
/// the runtime type of a request, stream query or domain event to the <c>IRequestRunner</c> call with its static types. Every integration
/// event handler is registered as a scoped service of its own type and listed once per event type it handles, with its consumer name
/// (<c>[Consumer]</c>, or its type name; 06 §4) and a typed invoker. So is every job handler, once per job type it runs, and every cron
/// job, with the name and default schedule of its <c>[CronJob]</c> (07 §1, §3); a cron job without it, or with a blank name, has no name
/// and is refused like a struct. Every process manager is listed with its messages and timeouts and gets an adapter that forwards its
/// domain and integration events to the process router (04 §9; <see cref="ProcessManagerEmitter"/>). Whether a job type has <c>[Job]</c>,
/// and whether it has one handler, the registry of the jobs checks at startup. A type the
/// registry cannot name (private, or inside a generic type), a generic or abstract type, and a handler or validator of a request, result,
/// item or event type the registry cannot name are left out, except a validator of a request or stream query the registry handles, a
/// domain or integration event handler of an event the registry can name, a job handler of a job it can name, a cron job, a process
/// manager with a message or timeout, a process manager with a message or timeout the registry cannot name or with a message it both
/// starts on and handles, and a handler,
/// validator or cron job that is a struct (which <c>AddScoped</c> refuses):
/// then <c>Register</c> throws <see cref="InvalidOperationException"/> naming it, so that no request runs unvalidated and no handler is
/// left out silently; it fails at startup rather than in the build, like the validators (04 §5 guarantee 1). Being
/// file-local, the registry is reached only through the attribute and is invisible to every other assembly, so that a friend assembly with
/// its own handlers does not clash with it.
/// </summary>
[Generator(LanguageNames.CSharp)]
internal sealed class HandlerRegistryGenerator : IIncrementalGenerator
{
    private static readonly SymbolDisplayFormat s_typeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var entries = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
                static (syntax, token) => ToEntries(syntax, token))
            .SelectMany(static (entries, _) => entries)
            .Collect();

        context.RegisterSourceOutput(entries, static (output, entries) => Emit(output, entries));
    }

    private static ImmutableArray<Entry> ToEntries(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        var compilation = syntax.SemanticModel.Compilation;
        if (syntax.SemanticModel.GetDeclaredSymbol(syntax.Node, token) is not INamedTypeSymbol { IsAbstract: false } type
            || type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return [];
        }

        if (!RegistryNaming.CanName(type, compilation))
        {
            // Not registrable; a validator is kept by name, so that Emit can refuse a handled request that would run without it, and an
            // event handler or job handler (not itself generic) of an event or job the registry can name, and a cron job (not itself
            // generic), so that Emit refuses it instead of leaving it out.
            return type.AllInterfaces.Select(contract => Contract(contract) switch
                {
                    "YAF.Application.Validation.IValidator`1" =>
                        new Entry(Kind.Unnamed, type.ToDisplayString(), contract.TypeArguments[0].ToDisplayString(s_typeFormat), null, 0),
                    "YAF.Application.IDomainEventHandler`1" or "YAF.Application.Messaging.IIntegrationEventHandler`1"
                        or "YAF.Application.Jobs.IJobHandler`1" or "YAF.Application.Scheduling.ICronJob"
                        when !type.IsGenericType && RegistryNaming.CanNameAll(contract.TypeArguments, compilation) =>
                        new Entry(Kind.UnnamedEventHandler, type.ToDisplayString(), string.Empty, null, 0),
                    _ => null,
                })
                .Append(!type.IsGenericType && ProcessManagerEmitter.StateOf(type) is not null && ProcessManagerEmitter.HasHandlers(type)
                    ? new Entry(Kind.UnnamedEventHandler, type.ToDisplayString(), string.Empty, null, 0)
                    : null)
                .OfType<Entry>()
                .ToImmutableArray();
        }

        var name = type.ToDisplayString(s_typeFormat);
        var entries = ImmutableArray.CreateBuilder<Entry>();
        if (ProcessManagerEmitter.StateOf(type) is { } state)
        {
            entries.AddRange(ProcessManagerEmitter.Entries(type, name, state.ToDisplayString(s_typeFormat), ExplicitConsumerName(type), s_typeFormat, compilation));
        }

        foreach (var contract in type.AllInterfaces)
        {
            var arguments = contract.TypeArguments.Select(argument => argument.ToDisplayString(s_typeFormat)).ToArray();
            var depth = Depth(contract.TypeArguments.FirstOrDefault());

            // The registry names a handler's type arguments in typeof, case and AddScoped; a declared request names only itself.
            var named = RegistryNaming.CanNameAll(contract.TypeArguments, compilation);
            switch (Contract(contract))
            {
                case "YAF.Application.IRequest`1" or "YAF.Application.IStreamQuery`1":
                    entries.Add(new Entry(Kind.Declared, name, name, null, 0));
                    break;
                case "YAF.Application.IRequestHandler`2" or "YAF.Application.IStreamQueryHandler`2" or "YAF.Application.IDomainEventHandler`1"
                    or "YAF.Application.Messaging.IIntegrationEventHandler`1" or "YAF.Application.Validation.IValidator`1"
                    or "YAF.Application.Jobs.IJobHandler`1" or "YAF.Application.Scheduling.ICronJob"
                    when type.TypeKind == TypeKind.Struct:
                    entries.Add(new Entry(Kind.StructHandler, type.ToDisplayString(), string.Empty, null, 0));
                    break;
                case "YAF.Application.IRequestHandler`2" when named:
                    entries.Add(new Entry(Kind.Request, name, arguments[0], arguments[1], depth));
                    break;
                case "YAF.Application.IStreamQueryHandler`2" when named:
                    entries.Add(new Entry(Kind.Stream, name, arguments[0], arguments[1], depth));
                    break;
                case "YAF.Application.IDomainEventHandler`1" when named:
                    entries.Add(new Entry(Kind.Event, name, arguments[0], null, depth));
                    break;
                case "YAF.Application.Messaging.IIntegrationEventHandler`1" when named:
                    entries.Add(new Entry(Kind.IntegrationEvent, name, arguments[0], ConsumerName(type), 0));
                    break;
                case "YAF.Application.Validation.IValidator`1" when named:
                    entries.Add(new Entry(Kind.Validator, name, arguments[0], null, 0));
                    break;
                case "YAF.Application.Jobs.IJobHandler`1" when named:
                    entries.Add(new Entry(Kind.Job, name, arguments[0], null, 0));
                    break;
                case "YAF.Application.Scheduling.ICronJob":
                    entries.Add(CronJob(type, name));
                    break;
            }
        }

        return entries.ToImmutable();
    }

    private static string Contract(INamedTypeSymbol contract) => contract.ContainingNamespace.ToDisplayString() + "." + contract.MetadataName;

    // The name in [Consumer] on the handler itself (the attribute is not inherited), or the handler's type name (06 §4).
    private static string ConsumerName(INamedTypeSymbol type) => ExplicitConsumerName(type) ?? type.Name;

    private static string? ExplicitConsumerName(INamedTypeSymbol type) =>
        type.GetAttributes()
            .Where(attribute => attribute.AttributeClass?.ToDisplayString() == "YAF.Application.Messaging.ConsumerAttribute")
            .Select(attribute => attribute.ConstructorArguments.FirstOrDefault().Value as string)
            .FirstOrDefault();

    // The name and default schedule in [CronJob] on the cron job itself (the attribute is not inherited); without it, or with a blank name,
    // the cron job has no name.
    private static Entry CronJob(INamedTypeSymbol type, string name)
    {
        var attribute = type.GetAttributes()
            .FirstOrDefault(attribute => attribute.AttributeClass?.ToDisplayString() == "YAF.Application.Scheduling.CronJobAttribute");
        if (attribute?.ConstructorArguments.FirstOrDefault().Value is not string cronName || string.IsNullOrWhiteSpace(cronName))
        {
            return new Entry(Kind.UnnamedCronJob, type.ToDisplayString(), string.Empty, null, 0);
        }

        var schedule = attribute.NamedArguments.Where(argument => argument.Key == "DefaultSchedule")
            .Select(argument => argument.Value.Value as string).FirstOrDefault();
        return new Entry(Kind.CronJob, name, cronName, schedule, 0);
    }

    // How many base types a request or event has, so that the switch tests a derived type before its base (no case subsumes a later one).
    internal static int Depth(ITypeSymbol? type)
    {
        var depth = 0;
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            depth++;
        }

        return depth;
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<Entry> found)
    {
        var entries = found.Distinct()
            .Where(entry => entry.Kind is not (Kind.Unnamed or Kind.UnnamedEventHandler or Kind.StructHandler or Kind.UnnamedCronJob
                or Kind.UnnamedProcessMessage or Kind.ProcessMessageTwice)).ToList();
        var unnamedEventHandlers = Names(found, Kind.UnnamedEventHandler);
        var structHandlers = Names(found, Kind.StructHandler);
        var unnamedCronJobs = Names(found, Kind.UnnamedCronJob);
        var unnamedProcessMessages = Names(found, Kind.UnnamedProcessMessage);
        var processMessagesTwice = Names(found, Kind.ProcessMessageTwice);
        if (entries.Count == 0 && unnamedEventHandlers.Count == 0 && structHandlers.Count == 0 && unnamedCronJobs.Count == 0
            && unnamedProcessMessages.Count == 0 && processMessagesTwice.Count == 0)
        {
            return;
        }

        // A process manager's adapter is registered and listed as a hand-written handler of its domain and integration events would be.
        entries.AddRange(ProcessManagerEmitter.AdapterEntries(entries).ToList());
        var register = new StringBuilder();
        foreach (var entry in entries.Where(entry => entry.Kind is Kind.Request or Kind.Stream or Kind.Event or Kind.Validator))
        {
            var service = entry.Kind switch
            {
                Kind.Request => $"global::YAF.Application.IRequestHandler<{entry.Target}, {entry.Result}>",
                Kind.Stream => $"global::YAF.Application.IStreamQueryHandler<{entry.Target}, {entry.Result}>",
                Kind.Event => $"global::YAF.Application.IDomainEventHandler<{entry.Target}>",
                _ => $"global::YAF.Application.Validation.IValidator<{entry.Target}>",
            };
            register.Append("            global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<")
                .Append(service).Append(", ").Append(entry.Type).AppendLine(">(services);");
        }

        // An integration event handler, a job handler and a cron job are registered once as their own type, whatever the number of events
        // or jobs they handle: the invoker of each registration resolves them by that type, so that two handlers of one event are both found.
        var integrationEventHandlers = entries.Where(entry => entry.Kind == Kind.IntegrationEvent).ToList();
        foreach (var handler in entries.Where(entry => entry.Kind is Kind.IntegrationEvent or Kind.Job or Kind.CronJob).Select(entry => entry.Type).Distinct())
        {
            register.Append("            global::Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions.AddScoped<")
                .Append(handler).AppendLine(">(services);");
        }

        var integrationEventRegistrations = string.Join(", ", integrationEventHandlers.Select(entry =>
            $"global::YAF.Application.Registration.IntegrationEventHandlerRegistration.Create<{entry.Target}, {entry.Type}>({SymbolDisplay.FormatLiteral(entry.Result!, quote: true)})"));

        var jobHandlerRegistrations = string.Join(", ", entries.Where(entry => entry.Kind == Kind.Job).Select(entry =>
            $"global::YAF.Application.Registration.JobHandlerRegistration.Create<{entry.Target}, {entry.Type}>()"));
        var cronJobRegistrations = string.Join(", ", entries.Where(entry => entry.Kind == Kind.CronJob).Select(entry =>
            $"global::YAF.Application.Registration.CronJobRegistration.Create<{entry.Type}>({SymbolDisplay.FormatLiteral(entry.Target, quote: true)}, {(entry.Result is null ? "null" : SymbolDisplay.FormatLiteral(entry.Result, quote: true))})"));

        // A validator the registry cannot name, of a request it handles, fails the registration instead of being left out (fail closed).
        var handled = entries.Where(entry => entry.Kind is Kind.Request or Kind.Stream).Select(entry => entry.Target).ToList();
        var unnamed = found.Where(entry => entry.Kind == Kind.Unnamed && handled.Contains(entry.Target)).Select(entry => entry.Type).Distinct().ToList();

        // So does an event handler it cannot name, a handler or validator that is a struct, which AddScoped cannot register, and a process
        // manager with a message it cannot name or with a message it both starts on and handles, which it neither lists nor adapts.
        var refusals = new[]
            {
                Refusal("name these validators of requests it handles, which would run unvalidated", unnamed, "internal, outside any generic type"),
                Refusal("name these event handlers, job handlers, cron jobs or process managers, which would never run", unnamedEventHandlers, "internal, outside any generic type"),
                Refusal("register these handlers or validators, which are structs", structHandlers, "a class"),
                Refusal("name these cron jobs, which have no [CronJob] with a name", unnamedCronJobs, "carry [CronJob(name)]"),
                Refusal("name these messages of process managers, which would never run", unnamedProcessMessages, "internal, outside any generic type"),
                Refusal("list these messages of process managers both as a start and as a continuation", processMessagesTwice,
                    "an IStartedBy message only, which also reaches a running process"),
            }
            .Where(refusal => refusal is not null).ToList();
        if (refusals.Count > 0)
        {
            register.Clear().Append("            throw new global::System.InvalidOperationException(\"").Append(string.Join(" ", refusals))
                .AppendLine("\");");
        }

        output.AddSource("YAF.HandlerRegistry.g.cs", $$"""
            // <auto-generated/>
            #nullable enable
            [assembly: global::YAF.Application.Registration.YafHandlers(typeof(global::YAF.Generated.YafHandlerRegistry))]

            namespace YAF.Generated
            {
                file sealed class YafHandlerRegistry : global::YAF.Application.Registration.IHandlerRegistry
                {
                    public global::System.Collections.Generic.IReadOnlyCollection<global::System.Type> DeclaredRequests { get; } =
                        new global::System.Type[] { {{TypeList(entries, Kind.Declared)}} };

                    public global::System.Collections.Generic.IReadOnlyCollection<global::System.Type> HandledRequests { get; } =
                        new global::System.Type[] { {{TypeList(entries, Kind.Request, Kind.Stream)}} };

                    public global::System.Collections.Generic.IReadOnlyCollection<global::YAF.Application.Registration.IntegrationEventHandlerRegistration> IntegrationEventHandlers { get; } =
                        new global::YAF.Application.Registration.IntegrationEventHandlerRegistration[] { {{integrationEventRegistrations}} };

                    public global::System.Collections.Generic.IReadOnlyCollection<global::YAF.Application.Registration.JobHandlerRegistration> JobHandlers { get; } =
                        new global::YAF.Application.Registration.JobHandlerRegistration[] { {{jobHandlerRegistrations}} };

                    public global::System.Collections.Generic.IReadOnlyCollection<global::YAF.Application.Registration.CronJobRegistration> CronJobs { get; } =
                        new global::YAF.Application.Registration.CronJobRegistration[] { {{cronJobRegistrations}} };

                    public global::System.Collections.Generic.IReadOnlyCollection<global::YAF.Application.Registration.ProcessManagerRegistration> ProcessManagers { get; } =
                        new global::YAF.Application.Registration.ProcessManagerRegistration[] { {{ProcessManagerEmitter.Registrations(entries)}} };

                    public void Register(global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                    {
            {{register}}        }

                    public bool TrySend<TResult>(global::YAF.Application.IRequest<TResult> request, global::YAF.Application.Registration.IRequestRunner runner, global::System.Threading.CancellationToken ct, out global::System.Threading.Tasks.ValueTask<TResult> result)
                    {
                        switch (request)
                        {
            {{Cases(entries, Kind.Request, entry => $"result = (global::System.Threading.Tasks.ValueTask<TResult>)(object)runner.SendAsync<{entry.Target}, {entry.Result}>(r, ct);")}}                default:
                                result = default;
                                return false;
                        }
                    }

                    public bool TryStream<TItem>(global::YAF.Application.IStreamQuery<TItem> query, global::YAF.Application.Registration.IRequestRunner runner, global::System.Threading.CancellationToken ct, out global::System.Collections.Generic.IAsyncEnumerable<TItem> items)
                    {
                        switch (query)
                        {
            {{Cases(entries, Kind.Stream, entry => $"items = (global::System.Collections.Generic.IAsyncEnumerable<TItem>)runner.StreamAsync<{entry.Target}, {entry.Result}>(r, ct);")}}                default:
                                items = global::System.Linq.AsyncEnumerable.Empty<TItem>();
                                return false;
                        }
                    }

                    public bool TryPublish(global::YAF.Domain.Events.IDomainEvent domainEvent, global::YAF.Application.Registration.IRequestRunner runner, global::System.Threading.CancellationToken ct, out global::System.Threading.Tasks.ValueTask<global::YAF.Core.Results.Result> result)
                    {
                        switch (domainEvent)
                        {
            {{Cases(entries, Kind.Event, entry => $"result = runner.PublishAsync<{entry.Target}>(r, ct);")}}                default:
                                result = default;
                                return false;
                        }
                    }
                }
            }

            {{ProcessManagerEmitter.Adapters(entries)}}
            """);
    }

    private static string? Refusal(string what, List<string> names, string fix) => names.Count == 0
        ? null
        : $"The generated handler registry cannot {what}: {string.Join(", ", names)}. Make each one {fix}.";

    private static List<string> Names(ImmutableArray<Entry> found, Kind kind) =>
        found.Where(entry => entry.Kind == kind).Select(entry => entry.Type).Distinct().ToList();

    private static string TypeList(List<Entry> entries, params Kind[] kinds) =>
        string.Join(", ", entries.Where(entry => kinds.Contains(entry.Kind)).Select(entry => $"typeof({entry.Target})").Distinct());

    // One case per target type, a derived type before its base; a request type handled twice (YAF4005) gets its first handler's case, and
    // an event type one case, in which the runner runs all its handlers.
    private static string Cases(List<Entry> entries, Kind kind, Func<Entry, string> call)
    {
        var cases = new StringBuilder();
        foreach (var entry in entries.Where(entry => entry.Kind == kind).GroupBy(entry => entry.Target).Select(group => group.First())
            .OrderByDescending(entry => entry.Depth))
        {
            cases.Append("                case ").Append(entry.Target).AppendLine(" r:")
                .Append("                    ").AppendLine(call(entry))
                .AppendLine("                    return true;");
        }

        return cases.ToString();
    }

    internal enum Kind
    {
        Declared,
        Request,
        Stream,
        Event,

        // An integration event handler: Target is the event, Result the consumer name.
        IntegrationEvent,
        Validator,

        // A job handler: Target is the job type.
        Job,

        // A cron job: Target is its name, Result its default schedule.
        CronJob,

        // A validator the registry cannot name: Type is its name for the message, Target the request it validates.
        Unnamed,

        // An event handler, job handler or cron job the registry cannot name, and a handler, validator or cron job that is a struct: Type is
        // its name for the message.
        UnnamedEventHandler,
        StructHandler,

        // A cron job without [CronJob]: Type is its name for the message.
        UnnamedCronJob,

        // A process manager: Target is its state type, Result its consumer name.
        Process,

        // A message that starts or continues a process, and a timeout: Type is the process manager, Target the message, Result "domain",
        // "integration" or null (neither: no adapter receives it; unused for a timeout, which arrives as a job).
        ProcessStart,
        ProcessMessage,
        ProcessTimeout,

        // A message or timeout of a process manager the registry cannot name, and a message the process manager both starts on and
        // handles: Type is "<message> of <process manager>" for the message.
        UnnamedProcessMessage,
        ProcessMessageTwice,
    }

    internal sealed record Entry(Kind Kind, string Type, string Target, string? Result, int Depth);
}
