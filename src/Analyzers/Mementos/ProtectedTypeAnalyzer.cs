using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF5002</c> on a member of a memento interface that is stored protected (<see cref="ProtectedMembers.IsProtected"/>: the
/// classifications of the member and of its type add up) but has a type the generated code cannot turn into bytes and back (05 §6; plan
/// 0023, decision log "Supported protected member types"). Supported are <c>string</c>, <c>byte[]</c>, <c>EmailAddress</c>,
/// <c>Currency</c>, <c>Percentage</c> and their nullable forms. Only in a compilation that references YAF.Domain.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class ProtectedTypeAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor UnsupportedType = new(
        "YAF5002",
        "Protected member has a type that cannot be protected",
        "'{0}' is stored protected, but its type '{1}' cannot be: use string, byte[], EmailAddress, Currency or Percentage",
        "YAF.Mementos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A classified memento member is encrypted, and the generated code converts its value to UTF-8 bytes and back without "
            + "reflection. It can do so for string, byte[] and the single-value value objects EmailAddress, Currency and Percentage, nullable "
            + "or not. Store the member as one of these, or split it into such members.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [UnsupportedType];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName(MementoDataGenerator.EntityMemento) is null)
            {
                return;
            }

            start.RegisterSymbolAction(Analyze, SymbolKind.Property);
        });
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        var property = (IPropertySymbol)context.Symbol;
        if (property is { IsStatic: true } or { IsIndexer: true }
            || property.ContainingType is not { TypeKind: TypeKind.Interface } memento
            || !MementoDataGenerator.Is(memento, MementoDataGenerator.EntityMemento)
            || !ProtectedMembers.IsProtected(property)
            || IsSupported(property.Type))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            UnsupportedType,
            property.Locations[0],
            property.Name,
            property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    // The types ProtectedMembers converts; a nullable reference type is the same symbol, a nullable value type is none of them.
    private static bool IsSupported(ITypeSymbol type) =>
        type.SpecialType == SpecialType.System_String
        || type is IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte }
        || type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            is "global::YAF.Domain.ValueObjects.EmailAddress"
            or "global::YAF.Domain.ValueObjects.Currency"
            or "global::YAF.Domain.ValueObjects.Percentage";
}
