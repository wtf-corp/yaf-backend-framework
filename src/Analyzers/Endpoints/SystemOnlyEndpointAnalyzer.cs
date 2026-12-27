using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YAF.Analyzers.Endpoints;

/// <summary>
/// Reports <c>YAF8003</c> where an endpoint names a request marked <c>[SystemOnly]</c> (08 §2): the type argument of a <c>MapYaf*</c>
/// route helper or of <c>.Dispatches&lt;TRequest&gt;()</c>, the request a controller action passes to a <c>Send</c> method of
/// <c>YafControllerBase</c>, and the type a <c>[Dispatches(typeof(…))]</c> names. Only the service's system actor sends such a request.
/// </summary>
/// <remarks>
/// The marker is not inherited, so only the request type's own attributes count, as at run time. The startup refusal of the endpoint
/// stays as the second layer.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class SystemOnlyEndpointAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor SystemOnlyMapped = new(
        "YAF8003",
        "System-only request mapped to an endpoint",
        "The request '{0}' is [SystemOnly] and cannot be mapped to an endpoint; only the service's system actor sends it",
        "YAF.Http",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A request marked [SystemOnly] is sent by consumers, jobs, cron handlers and process managers only. An endpoint that "
            + "dispatches it would expose it to callers, and the host refuses to start with it.");

    private sealed record Types(INamedTypeSymbol SystemOnly, INamedTypeSymbol? ControllerBase, INamedTypeSymbol? DispatchesAttribute);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [SystemOnlyMapped];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            if (compilation.GetTypeByMetadataName("YAF.Application.Authorization.SystemOnlyAttribute") is not { } systemOnly)
            {
                return;
            }

            var types = new Types(
                systemOnly,
                compilation.GetTypeByMetadataName("YAF.Http.Controllers.YafControllerBase"),
                compilation.GetTypeByMetadataName("YAF.Http.Controllers.DispatchesAttribute"));
            start.RegisterOperationAction(operation => AnalyzeInvocation(operation, types), OperationKind.Invocation);
            if (types.DispatchesAttribute is not null)
            {
                start.RegisterSymbolAction(symbol => AnalyzeMethod(symbol, types), SymbolKind.Method);
            }
        });
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, Types types)
    {
        var invocation = (IInvocationOperation)context.Operation;
        var method = invocation.TargetMethod;
        var helper = method.ContainingType?.ToDisplayString() switch
        {
            "YAF.Http.MinimalApis.YafRouteBuilderExtensions" => method.Name.StartsWith("MapYaf", StringComparison.Ordinal),
            "YAF.Http.Authorization.YafEndpointConventionBuilderExtensions" => method.Name == "Dispatches",
            _ => false,
        };
        if (helper && method.TypeArguments.Length == 1)
        {
            Report(method.TypeArguments[0], invocation.Syntax.GetLocation(), types, context.ReportDiagnostic);
        }
        else if (types.ControllerBase is not null
            && SymbolEqualityComparer.Default.Equals(method.OriginalDefinition.ContainingType, types.ControllerBase)
            && method.Name.StartsWith("Send", StringComparison.Ordinal)
            && invocation.Arguments.FirstOrDefault(static argument => argument.Parameter?.Ordinal == 0) is { } request)
        {
            var value = request.Value is IConversionOperation { IsImplicit: true } conversion ? conversion.Operand : request.Value;
            Report(value.Type, request.Syntax.GetLocation(), types, context.ReportDiagnostic);
        }
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context, Types types)
    {
        foreach (var attribute in context.Symbol.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.DispatchesAttribute)
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is ITypeSymbol request
                && attribute.ApplicationSyntaxReference is { } syntax)
            {
                Report(request, syntax.GetSyntax(context.CancellationToken).GetLocation(), types, context.ReportDiagnostic);
            }
        }
    }

    private static void Report(ITypeSymbol? request, Location location, Types types, Action<Diagnostic> report)
    {
        if (request is not null
            && request.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.SystemOnly)))
        {
            report(Diagnostic.Create(SystemOnlyMapped, location, request.ToDisplayString()));
        }
    }
}
