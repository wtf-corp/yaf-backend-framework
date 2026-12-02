using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YAF.Analyzers.Authorization;

/// <summary>
/// Reports <c>YAF4003</c> on each <c>[RequiresPermission(feature, permission)]</c> whose pair no capability catalogue of the
/// compilation declares, also when the compilation has none (04 §8). A catalogue is a type that implements <c>ICapabilityCatalog</c>;
/// its pairs are read from the constant arguments of <c>Feature.Define</c> and <c>Permission.Define</c> in the initialisers of its
/// static fields. The pair <c>yaf</c>, <c>cross-tenant</c> is always known. A name the analyzer cannot read as a constant matches every
/// name, so that nothing is reported that a catalogue might declare.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class PermissionAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor UndeclaredPermission = new(
        "YAF4003",
        "Permission declared in no capability catalogue",
        "No capability catalogue of this compilation declares the permission '{1}' of feature '{0}'",
        "YAF.Application",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A request may name only a permission its service declares. Declare the pair in a capability catalogue, or correct the names.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [UndeclaredPermission];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            var marker = compilation.GetTypeByMetadataName("YAF.Application.Authorization.RequiresPermissionAttribute");
            var catalogue = compilation.GetTypeByMetadataName("YAF.Application.Authorization.ICapabilityCatalog");
            var feature = compilation.GetTypeByMetadataName("YAF.Application.Authorization.Feature");
            var permission = compilation.GetTypeByMetadataName("YAF.Application.Authorization.Permission");
            if (marker is null || catalogue is null || feature is null || permission is null)
            {
                return;
            }

            var declared = new ConcurrentBag<Pair> { new("yaf", "cross-tenant") };
            var required = new ConcurrentBag<(Pair Pair, Location Location)>();
            start.RegisterOperationAction(
                operation => CollectDeclared((IFieldInitializerOperation)operation.Operation, catalogue, feature, permission, declared),
                OperationKind.FieldInitializer);
            start.RegisterSymbolAction(symbol => CollectRequired((INamedTypeSymbol)symbol.Symbol, marker, required), SymbolKind.NamedType);
            start.RegisterCompilationEndAction(end =>
            {
                foreach (var (pair, location) in required)
                {
                    if (!declared.Any(candidate => candidate.Matches(pair)))
                    {
                        end.ReportDiagnostic(Diagnostic.Create(UndeclaredPermission, location, pair.Feature, pair.Permission));
                    }
                }
            });
        });
    }

    private static void CollectDeclared(
        IFieldInitializerOperation initializer,
        INamedTypeSymbol catalogue,
        INamedTypeSymbol feature,
        INamedTypeSymbol permission,
        ConcurrentBag<Pair> declared)
    {
        if (!initializer.InitializedFields.Any(field => field.IsStatic && field.ContainingType.AllInterfaces.Contains(catalogue, SymbolEqualityComparer.Default)))
        {
            return;
        }

        foreach (var call in initializer.Value.DescendantsAndSelf().OfType<IInvocationOperation>().Where(call => IsDefine(call, feature)))
        {
            var featureName = Name(call);
            var permissions = call.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 1)?.Value;
            if (permissions is not IArrayCreationOperation { Initializer: { } elements })
            {
                // The permissions are not written out in the call: any of them may be declared.
                declared.Add(new Pair(featureName, null));
                continue;
            }

            foreach (var element in elements.ElementValues)
            {
                declared.Add(new Pair(featureName, element is IInvocationOperation define && IsDefine(define, permission) ? Name(define) : null));
            }
        }
    }

    private static void CollectRequired(INamedTypeSymbol type, INamedTypeSymbol marker, ConcurrentBag<(Pair, Location)> required)
    {
        foreach (var attribute in type.GetAttributes())
        {
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker)
                && attribute.ConstructorArguments.Length == 2
                && attribute.ConstructorArguments[0].Value is string featureName
                && attribute.ConstructorArguments[1].Value is string permissionName
                && attribute.ApplicationSyntaxReference is { } syntax)
            {
                required.Add((new Pair(featureName, permissionName), Location.Create(syntax.SyntaxTree, syntax.Span)));
            }
        }
    }

    private static bool IsDefine(IInvocationOperation call, INamedTypeSymbol type) =>
        call.TargetMethod is { Name: "Define", IsStatic: true } method && SymbolEqualityComparer.Default.Equals(method.ContainingType, type);

    private static string? Name(IInvocationOperation define) =>
        define.Arguments.FirstOrDefault(argument => argument.Parameter?.Ordinal == 0)?.Value.ConstantValue is { HasValue: true, Value: string name }
            ? name
            : null;

    /// <summary>A feature and a permission; <see langword="null"/> in a declared pair stands for a name that could not be read.</summary>
    private sealed record Pair(string? Feature, string? Permission)
    {
        public bool Matches(Pair required) =>
            (Feature is null || Feature == required.Feature) && (Permission is null || Permission == required.Permission);
    }
}
