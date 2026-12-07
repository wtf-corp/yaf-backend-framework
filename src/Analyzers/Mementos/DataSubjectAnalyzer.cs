using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF2012</c> on a memento interface, an interface deriving from <c>IEntityMemento</c>, that has a member classified
/// <c>[PersonalData]</c> or <c>[SensitivePersonalData]</c>, on itself or on its type, declared or inherited, but neither implements
/// <c>IDataSubjectOwnedMemento</c> nor is marked <c>[NoDataSubject]</c>; and on a <c>[NoDataSubject]</c> without a reason (02 §11, row
/// "Data subject"; 05 §6). Without one of the two the field protector cannot choose the key. A child memento is checked on its own: its
/// aggregate's data subject is not its own. Only in a compilation that references YAF.Domain and YAF.Core.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class DataSubjectAnalyzer : DiagnosticAnalyzer
{
    private const string EntityMementoName = "YAF.Domain.Mementos.IEntityMemento";

    private const string DataSubjectOwnedName = "YAF.Domain.Mementos.IDataSubjectOwnedMemento";

    private const string NoDataSubjectName = "YAF.Domain.Mementos.NoDataSubjectAttribute";

    private const string PersonalName = "YAF.Core.Classification.PersonalDataAttribute";

    private const string SensitivePersonalName = "YAF.Core.Classification.SensitivePersonalDataAttribute";

    public static readonly DiagnosticDescriptor NoDataSubject = new(
        "YAF2012",
        "Memento names no data subject",
        "'{0}' {1}",
        "YAF.Mementos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A memento with personal data says whose data it is, so that its members are encrypted with that data subject's key: "
            + "implement IDataSubjectOwnedMemento. If the data belongs to no single person, mark the memento [NoDataSubject(\"reason\")]; "
            + "the reason is listed in the data inventory.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [NoDataSubject];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            var entityMemento = compilation.GetTypeByMetadataName(EntityMementoName);
            var dataSubjectOwned = compilation.GetTypeByMetadataName(DataSubjectOwnedName);
            var noDataSubject = compilation.GetTypeByMetadataName(NoDataSubjectName);
            var personal = compilation.GetTypeByMetadataName(PersonalName);
            var sensitivePersonal = compilation.GetTypeByMetadataName(SensitivePersonalName);
            if (entityMemento is null || dataSubjectOwned is null || noDataSubject is null || personal is null || sensitivePersonal is null)
            {
                return;
            }

            var types = new Types(entityMemento, dataSubjectOwned, noDataSubject, personal, sensitivePersonal);
            start.RegisterSymbolAction(symbol => Analyze(symbol, types), SymbolKind.NamedType);
        });
    }

    private static void Analyze(SymbolAnalysisContext context, Types types)
    {
        var memento = (INamedTypeSymbol)context.Symbol;
        if (memento.TypeKind != TypeKind.Interface || !Implements(memento, types.EntityMemento))
        {
            return;
        }

        var marker = memento.GetAttributes().FirstOrDefault(attribute => Is(attribute, types.NoDataSubject));
        if (marker is not null)
        {
            if (!HasReason(marker))
            {
                var location = marker.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? memento.Locations[0];
                context.ReportDiagnostic(Diagnostic.Create(NoDataSubject, location, memento.ToDisplayString(), "is marked [NoDataSubject] without a reason"));
            }

            return;
        }

        if (Implements(memento, types.DataSubjectOwned))
        {
            return;
        }

        var personal = memento.GetMembers().Concat(memento.AllInterfaces.SelectMany(inherited => inherited.GetMembers()))
            .OfType<IPropertySymbol>()
            .FirstOrDefault(property => IsPersonal(property, types));
        if (personal is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                NoDataSubject,
                memento.Locations[0],
                memento.ToDisplayString(),
                $"holds personal data in '{personal.Name}' but names no data subject"));
        }
    }

    // The classifications of the member and of its type add up; a nullable value type is classified by its underlying type.
    private static bool IsPersonal(IPropertySymbol property, Types types)
    {
        var type = property.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : property.Type;
        return property.GetAttributes().Concat(type.GetAttributes())
            .Any(attribute => Is(attribute, types.Personal) || Is(attribute, types.SensitivePersonal));
    }

    private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol contract) =>
        SymbolEqualityComparer.Default.Equals(type, contract)
        || type.AllInterfaces.Any(inherited => SymbolEqualityComparer.Default.Equals(inherited, contract));

    private static bool HasReason(AttributeData marker) =>
        marker.ConstructorArguments.Length == 1 && marker.ConstructorArguments[0].Value is string reason && !string.IsNullOrWhiteSpace(reason);

    private static bool Is(AttributeData attribute, INamedTypeSymbol type) =>
        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, type);

    private sealed record Types(
        INamedTypeSymbol EntityMemento,
        INamedTypeSymbol DataSubjectOwned,
        INamedTypeSymbol NoDataSubject,
        INamedTypeSymbol Personal,
        INamedTypeSymbol SensitivePersonal);
}
