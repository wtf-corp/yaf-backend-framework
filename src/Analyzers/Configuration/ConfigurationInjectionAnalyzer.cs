using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Configuration;

/// <summary>
/// Reports <c>YAF10001</c> on a parameter of type <c>IConfiguration</c>, or of a type that implements it such as
/// <c>IConfigurationSection</c>, of a constructor that a container can call: a public or internal instance constructor, primary
/// constructors included (10 §1 rule 1; ADR-0017). Composition roots and <c>Add*</c> extensions read the configuration through
/// methods, top-level statements and lambdas, which the rule leaves alone; a private or protected constructor is not injection.
/// Only in a compilation that has <c>IConfiguration</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class ConfigurationInjectionAnalyzer : DiagnosticAnalyzer
{
    // Microsoft.Extensions.Configuration.Abstractions 11.0.
    private const string ConfigurationName = "Microsoft.Extensions.Configuration.IConfiguration";

    public static readonly DiagnosticDescriptor ConfigurationInjected = new(
        "YAF10001",
        "IConfiguration injected outside a composition root",
        "The constructor of '{0}' takes '{1}'; inject IOptions<T> or IOptionsMonitor<T> instead",
        "YAF.Configuration",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Typed options are the only access path to configuration. IConfiguration is read only in composition roots and "
            + "Add* extensions, which bind it to an options class with AddYafOptions; services, handlers and middleware inject "
            + "IOptions<T> or IOptionsMonitor<T>.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [ConfigurationInjected];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var configuration = start.Compilation.GetTypeByMetadataName(ConfigurationName);
            if (configuration is null)
            {
                return;
            }

            start.RegisterSymbolAction(symbol => Analyze(symbol, configuration), SymbolKind.Method);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol configuration)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method is not { MethodKind: MethodKind.Constructor, IsStatic: false, IsImplicitlyDeclared: false }
            || method.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            return;
        }

        foreach (var parameter in method.Parameters)
        {
            if (IsConfiguration(parameter.Type, configuration))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    ConfigurationInjected,
                    parameter.Locations[0],
                    method.ContainingType.ToDisplayString(),
                    parameter.Type.ToDisplayString()));
            }
        }
    }

    private static bool IsConfiguration(ITypeSymbol type, INamedTypeSymbol configuration) =>
        SymbolEqualityComparer.Default.Equals(type, configuration)
        || type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract, configuration));
}
