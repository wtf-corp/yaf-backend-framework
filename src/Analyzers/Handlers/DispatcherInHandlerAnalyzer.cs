using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Handlers;

/// <summary>
/// Reports <c>YAF4002</c> on each constructor parameter, field or property of type <c>IDispatcher</c> declared by a class or struct that
/// implements <c>IRequestHandler&lt;TRequest, TResult&gt;</c> or <c>IDomainEventHandler&lt;TEvent&gt;</c> (04 §2). Entry points such as
/// endpoints, consumers and jobs dispatch and are not reported, nor is generated code.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class DispatcherInHandlerAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor DispatcherInHandler = new(
        "YAF4002",
        "Dispatcher used inside a handler",
        "The handler '{0}' takes IDispatcher through '{1}'",
        "YAF.Application",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A request handler or a domain event handler does not dispatch other requests. Compose the requests in the entry point "
            + "(an endpoint, a consumer, a job), or raise a domain event.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [DispatcherInHandler];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var dispatcher = start.Compilation.GetTypeByMetadataName("YAF.Application.IDispatcher");
            var contracts = new[]
                {
                    start.Compilation.GetTypeByMetadataName("YAF.Application.IRequestHandler`2"),
                    start.Compilation.GetTypeByMetadataName("YAF.Application.IDomainEventHandler`1"),
                }
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();
            if (dispatcher is null || contracts.IsEmpty)
            {
                return;
            }

            start.RegisterSymbolAction(symbol => Analyze(symbol, dispatcher, contracts), SymbolKind.NamedType);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol dispatcher, ImmutableArray<INamedTypeSymbol> contracts)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct)
            || !type.AllInterfaces.Any(contract => contracts.Contains(contract.OriginalDefinition, SymbolEqualityComparer.Default)))
        {
            return;
        }

        var members = type.InstanceConstructors.SelectMany(static constructor => constructor.Parameters)
            .Concat<ISymbol>(type.GetMembers().Where(static member => !member.IsImplicitlyDeclared));
        foreach (var member in members)
        {
            var memberType = member switch
            {
                IParameterSymbol parameter => parameter.Type,
                IFieldSymbol field => field.Type,
                IPropertySymbol property => property.Type,
                _ => null,
            };
            if (SymbolEqualityComparer.Default.Equals(memberType, dispatcher))
            {
                context.ReportDiagnostic(Diagnostic.Create(DispatcherInHandler, member.Locations[0], type.ToDisplayString(), member.Name));
            }
        }
    }
}
