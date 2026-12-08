using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF5002</c> on a member of a memento interface, declared on it or inherited from any interface, that is stored protected
/// (<see cref="ProtectedMembers.IsProtected"/>: the classifications of the member and of its type add up) but has a type the generated code
/// cannot turn into bytes and back (05 §6; plan 0023, decision log "Supported protected member types"; <see
/// cref="ProtectedMembers.IsConvertible"/>, the generator's own table). It is reported on the member, or on the memento when the member is
/// not in source. Only in a compilation that references YAF.Domain.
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

            start.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
        });
    }

    // The memento's properties as the generator collects them: its own and those of every interface it extends. A member declared on
    // another memento interface is reported when that interface is visited, so that it is reported once.
    private static void Analyze(SymbolAnalysisContext context)
    {
        var memento = (INamedTypeSymbol)context.Symbol;
        if (memento.TypeKind != TypeKind.Interface || !MementoDataGenerator.Is(memento, MementoDataGenerator.EntityMemento))
        {
            return;
        }

        foreach (var property in memento.AllInterfaces.Insert(0, memento).SelectMany(contract => contract.GetMembers()).OfType<IPropertySymbol>())
        {
            if (property is { IsStatic: true } or { IsIndexer: true }
                || (!SymbolEqualityComparer.Default.Equals(property.ContainingType, memento)
                    && MementoDataGenerator.Is(property.ContainingType, MementoDataGenerator.EntityMemento))
                || IsChildCollection(property)
                || !ProtectedMembers.IsProtected(property)
                || ProtectedMembers.IsConvertible(property.Type))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                UnsupportedType,
                property.Locations.FirstOrDefault(location => location.IsInSource) ?? memento.Locations[0],
                property.Name,
                property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }
    }

    // A list of child mementos, which the generator maps as rows of their own rather than as a member.
    private static bool IsChildCollection(IPropertySymbol property) =>
        property.Type is INamedTypeSymbol { ConstructedFrom.SpecialType: SpecialType.System_Collections_Generic_IList_T } list
        && MementoDataGenerator.Child(list.TypeArguments[0]) is not null;
}
