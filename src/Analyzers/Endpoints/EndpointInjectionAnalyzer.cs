using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YAF.Analyzers.Endpoints;

/// <summary>
/// Reports <c>YAF8001</c> on a parameter of an endpoint whose type is a data access or domain type (08 §2): one that derives from
/// <c>DbContext</c>, implements <c>IAggregateRoot</c>, is declared in <c>YAF.Domain</c> or in an app's domain assembly (an assembly whose
/// name ends in <c>.Domain</c>), or whose name ends in <c>Repository</c>, the convention of 05 §3. A typed id is a route value, not data
/// access, and is left alone. An array, a <c>Nullable&lt;T&gt;</c> or another generic type is reported when its element type or one of its
/// type arguments is, at any depth.
/// </summary>
/// <remarks>
/// An endpoint is a controller (a class derived from <c>ControllerBase</c>), whose constructors and actions are checked, or a minimal API
/// endpoint (a class that implements <c>IEndpoint</c>), whose constructors, methods other than <c>Map</c>, lambdas and local functions are
/// checked: those are the handlers whose parameters the host injects.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class EndpointInjectionAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor DataAccessInjected = new(
        "YAF8001",
        "Data access or domain type injected into an endpoint",
        "The endpoint '{0}' takes '{1}', a data access or domain type; send a request through IDispatcher instead",
        "YAF.Http",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An endpoint holds no logic: it binds, builds the request, sends it through IDispatcher and maps the result. A repository, "
            + "a DbContext or a domain type in an endpoint bypasses the pipeline's authorization, validation, transaction and audit.");

    private sealed record Types(
        INamedTypeSymbol? Endpoint,
        INamedTypeSymbol? Controller,
        INamedTypeSymbol? DbContext,
        INamedTypeSymbol? AggregateRoot,
        INamedTypeSymbol? TypedId);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [DataAccessInjected];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            var types = new Types(
                compilation.GetTypeByMetadataName("YAF.Http.MinimalApis.IEndpoint"),
                compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase"),
                compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext"),
                compilation.GetTypeByMetadataName("YAF.Domain.IAggregateRoot"),
                compilation.GetTypeByMetadataName("YAF.Core.Ids.TypedIdAttribute"));
            if (types.Endpoint is null && types.Controller is null)
            {
                return;
            }

            start.RegisterSymbolAction(symbol => AnalyzeMethod(symbol, types), SymbolKind.Method);
            start.RegisterOperationAction(
                operation => AnalyzeHandler(operation, types),
                OperationKind.AnonymousFunction,
                OperationKind.LocalFunction);
        });
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context, Types types)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (method.IsImplicitlyDeclared)
        {
            return;
        }

        var checkedHere = method.MethodKind switch
        {
            MethodKind.Constructor => IsController(method.ContainingType, types) || IsEndpoint(method.ContainingType, types),
            MethodKind.Ordinary when IsController(method.ContainingType, types) =>
                method is { DeclaredAccessibility: Accessibility.Public, IsStatic: false }
                && !method.GetAttributes().Any(static attribute =>
                    attribute.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Mvc.NonActionAttribute"),
            MethodKind.Ordinary => IsEndpoint(method.ContainingType, types) && !(method.IsStatic && method.Name == "Map"),
            _ => false,
        };
        if (checkedHere)
        {
            Report(method, method.ContainingType, types, context.ReportDiagnostic);
        }
    }

    private static void AnalyzeHandler(OperationAnalysisContext context, Types types)
    {
        var handler = context.Operation switch
        {
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            ILocalFunctionOperation local => local.Symbol,
            _ => null,
        };
        if (handler?.ContainingType is { } type && IsEndpoint(type, types))
        {
            Report(handler, type, types, context.ReportDiagnostic);
        }
    }

    private static void Report(IMethodSymbol method, INamedTypeSymbol endpoint, Types types, Action<Diagnostic> report)
    {
        foreach (var parameter in method.Parameters)
        {
            if (IsDataAccess(parameter.Type, types) && parameter.Locations.FirstOrDefault(static location => location.IsInSource) is { } location)
            {
                report(Diagnostic.Create(DataAccessInjected, location, endpoint.ToDisplayString(), parameter.Type.ToDisplayString()));
            }
        }
    }

    private static bool IsEndpoint(INamedTypeSymbol type, Types types) =>
        types.Endpoint is not null && type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract, types.Endpoint));

    private static bool IsController(INamedTypeSymbol type, Types types) => DerivesFrom(type, types.Controller);

    // Each step goes to a part of the type as it is written, so the recursion ends. The constraints of a type parameter are not followed.
    private static bool IsDataAccess(ITypeSymbol type, Types types)
    {
        if (type is IArrayTypeSymbol array)
        {
            return IsDataAccess(array.ElementType, types);
        }

        if (type is not INamedTypeSymbol named
            || named.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.TypedId)))
        {
            return false;
        }

        var assembly = named.ContainingAssembly?.Name;
        return DerivesFrom(named, types.DbContext)
            || (types.AggregateRoot is not null
                && (SymbolEqualityComparer.Default.Equals(named, types.AggregateRoot)
                    || named.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract, types.AggregateRoot))))
            || assembly == "YAF.Domain"
            || (assembly?.EndsWith(".Domain", StringComparison.Ordinal) ?? false)
            || named.Name.EndsWith("Repository", StringComparison.Ordinal)
            || named.TypeArguments.Any(argument => IsDataAccess(argument, types));
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol? baseType)
    {
        for (var current = type.BaseType; baseType is not null && current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
