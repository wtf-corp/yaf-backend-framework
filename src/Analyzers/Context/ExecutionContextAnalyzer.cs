using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Context;

/// <summary>
/// Reports <c>YAF4004</c> on an execution context created or replaced outside YAF's entry points (04 §7, 09 §4 item 8): a type that
/// implements <c>IExecutionContext</c>, <c>IExecutionContextAccessor</c> or <c>ITenantScope</c>, and each <c>new ExecutionContextSeed(…)</c>.
/// YAF's own assemblies are exempt by their exact name; an assembly whose name only starts with <c>YAF.</c> is not.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class ExecutionContextAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor ContextOutsideYaf = new(
        "YAF4004",
        "Execution context created outside YAF",
        "'{0}' {1}; only YAF's entry points create an execution context",
        "YAF.Application",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Application code reads the execution context and never creates or replaces one. Take IExecutionContextAccessor or "
            + "ITenantScope from the container; in tests use FakeExecutionContext.");

    private static readonly string[] s_yafAssemblies =
    [
        "YAF.Application",
        "YAF.Http",
        "YAF.Infrastructure",
        "YAF.Persistence.EfCore",
        "YAF.Persistence.EfCore.PostgreSql",
        "YAF.Testing",
        "YAF.Testing.Integration",
    ];

    private static readonly string[] s_contextInterfaces =
    [
        "YAF.Application.Context.IExecutionContext",
        "YAF.Application.Context.IExecutionContextAccessor",
        "YAF.Application.Context.ITenantScope",
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [ContextOutsideYaf];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            if (compilation.AssemblyName is { } name && s_yafAssemblies.Contains(name, StringComparer.Ordinal))
            {
                return;
            }

            var interfaces = s_contextInterfaces
                .Select(compilation.GetTypeByMetadataName)
                .OfType<INamedTypeSymbol>()
                .ToImmutableArray();
            var seed = compilation.GetTypeByMetadataName("YAF.Application.Context.ExecutionContextSeed");
            if (interfaces.IsEmpty && seed is null)
            {
                return;
            }

            start.RegisterSymbolAction(symbol => AnalyzeType(symbol, interfaces), SymbolKind.NamedType);
            if (seed is not null)
            {
                start.RegisterOperationAction(operation => AnalyzeCreation(operation, seed), OperationKind.ObjectCreation);
            }
        });
    }

    private static void AnalyzeType(SymbolAnalysisContext context, ImmutableArray<INamedTypeSymbol> interfaces)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind == TypeKind.Interface || type.Locations.IsEmpty)
        {
            return;
        }

        foreach (var implemented in interfaces.Where(candidate => type.AllInterfaces.Contains(candidate, SymbolEqualityComparer.Default)))
        {
            context.ReportDiagnostic(Diagnostic.Create(ContextOutsideYaf, type.Locations[0], type.Name, $"implements '{implemented.Name}'"));
        }
    }

    private static void AnalyzeCreation(OperationAnalysisContext context, INamedTypeSymbol seed)
    {
        if (SymbolEqualityComparer.Default.Equals(context.Operation.Type, seed))
        {
            context.ReportDiagnostic(Diagnostic.Create(ContextOutsideYaf, context.Operation.Syntax.GetLocation(), seed.Name, "is created here"));
        }
    }
}
