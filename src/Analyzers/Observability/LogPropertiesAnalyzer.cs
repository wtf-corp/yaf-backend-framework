using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Observability;

/// <summary>
/// Reports <c>YAF12001</c> on a parameter marked <c>[LogProperties]</c> whose type is not classified (12 §2 rule 4): the type itself
/// carries no data classification, and one or more of the public instance properties the logging generator would log, its own or
/// inherited, carries neither a classification nor <c>[LogPropertyIgnore]</c> and is neither of a classified type (a classification on a
/// type applies to every member of that type) nor of a kind that defaults to <c>Internal</c>: numeric, boolean, date, enum and typed id
/// (11 §2). Only in a compilation that has <c>LogPropertiesAttribute</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class LogPropertiesAnalyzer : DiagnosticAnalyzer
{
    // Microsoft.Extensions.Telemetry.Abstractions 11.0.1 and Microsoft.Extensions.Compliance.Abstractions 11.0.1.
    private const string LogPropertiesName = "Microsoft.Extensions.Logging.LogPropertiesAttribute";
    private const string LogPropertyIgnoreName = "Microsoft.Extensions.Logging.LogPropertyIgnoreAttribute";
    private const string ClassificationName = "Microsoft.Extensions.Compliance.Classification.DataClassificationAttribute";
    private const string TypedIdName = "YAF.Core.Ids.ITypedId";

    public static readonly DiagnosticDescriptor UnclassifiedLogProperties = new(
        "YAF12001",
        "LogProperties on an unclassified type",
        "The type '{0}' is logged with [LogProperties] and has unclassified properties: {1}",
        "YAF.Observability",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "[LogProperties] logs every public property of the type, and redaction can only honour a classification that is "
            + "there. Classify the type, or each of its properties, or exclude a property with [LogPropertyIgnore].");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [UnclassifiedLogProperties];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var logProperties = start.Compilation.GetTypeByMetadataName(LogPropertiesName);
            if (logProperties is null)
            {
                return;
            }

            var attributes = new Attributes(
                logProperties,
                start.Compilation.GetTypeByMetadataName(LogPropertyIgnoreName),
                start.Compilation.GetTypeByMetadataName(ClassificationName),
                start.Compilation.GetTypeByMetadataName(TypedIdName));
            start.RegisterSymbolAction(symbol => Analyze(symbol, attributes), SymbolKind.Method);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, Attributes attributes)
    {
        var method = (IMethodSymbol)context.Symbol;

        // The implementation part of a partial method repeats the parameters of its definition, which is analysed instead.
        if (method.PartialDefinitionPart is not null)
        {
            return;
        }

        foreach (var parameter in method.Parameters)
        {
            if (!Has(parameter, attributes.LogProperties) || IsClassified(parameter.Type, attributes))
            {
                continue;
            }

            var unclassified = Properties(Unwrap(parameter.Type))
                .GroupBy(static property => property.Name, StringComparer.Ordinal)
                .Where(group => !group.Any(property => Has(property, attributes.LogPropertyIgnore)
                    || IsClassified(property, attributes) || IsClassified(property.Type, attributes)
                    || IsInternalByDefault(Unwrap(property.Type), attributes)))
                .Select(static group => group.Key)
                .OrderBy(static name => name, StringComparer.Ordinal)
                .ToList();
            if (unclassified.Count > 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    UnclassifiedLogProperties,
                    parameter.Locations[0],
                    Unwrap(parameter.Type).ToDisplayString(),
                    "'" + string.Join("', '", unclassified) + "'"));
            }
        }
    }

    // The public instance properties with a getter that the generator logs: the type's own, its base types' and, for an interface,
    // those of the interfaces it extends.
    private static IEnumerable<IPropertySymbol> Properties(ITypeSymbol type)
    {
        var types = type.TypeKind == TypeKind.Interface ? type.AllInterfaces.Insert(0, (INamedTypeSymbol)type) : BaseTypes(type);
        return types
            .SelectMany(static declaring => declaring.GetMembers())
            .OfType<IPropertySymbol>()
            .Where(static property => property is { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, GetMethod: not null });
    }

    private static IEnumerable<ITypeSymbol> BaseTypes(ITypeSymbol type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            yield return current;
        }
    }

    // A classification on the type applies to every member of that type (11 §2); Nullable<T> is classified by its T.
    private static bool IsClassified(ITypeSymbol type, Attributes attributes) => IsClassified((ISymbol)Unwrap(type), attributes);

    private static bool IsClassified(ISymbol symbol, Attributes attributes) =>
        attributes.Classification is not null
        && symbol.GetAttributes().Any(applied => InheritsFrom(applied.AttributeClass, attributes.Classification));

    // The kinds of member that default to Internal (11 §2); every other member needs a classification.
    private static bool IsInternalByDefault(ITypeSymbol type, Attributes attributes) =>
        type.TypeKind == TypeKind.Enum
        || type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_Double and not SpecialType.System_Char
            or SpecialType.System_DateTime
        || type.ToDisplayString() is "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly"
        || type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract, attributes.TypedId));

    private static ITypeSymbol Unwrap(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    private static bool Has(ISymbol symbol, INamedTypeSymbol? attribute) =>
        attribute is not null && symbol.GetAttributes().Any(applied => SymbolEqualityComparer.Default.Equals(applied.AttributeClass, attribute));

    private static bool InheritsFrom(INamedTypeSymbol? type, INamedTypeSymbol baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Attributes(
        INamedTypeSymbol logProperties,
        INamedTypeSymbol? logPropertyIgnore,
        INamedTypeSymbol? classification,
        INamedTypeSymbol? typedId)
    {
        public INamedTypeSymbol LogProperties { get; } = logProperties;

        public INamedTypeSymbol? LogPropertyIgnore { get; } = logPropertyIgnore;

        public INamedTypeSymbol? Classification { get; } = classification;

        public INamedTypeSymbol? TypedId { get; } = typedId;
    }
}
