using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Ids;

/// <summary>
/// Reports <c>YAF2009</c> on each parameter of type <see cref="Guid"/> or <c>Guid?</c> named <c>id</c> or <c>*Id</c> of a method,
/// constructor or indexer that is public or protected in a public type (02 §3; plan 0006, Q4), and of any member of a job (a type
/// that implements <c>IJob</c>, itself or through a base type) whatever the accessibility of the job or the member (ADR-0048
/// decision 6). Only in a compilation that references YAF.Core. Generated code and the <c>From(Guid)</c> of a typed id are not
/// reported, nor is a member of an integration event contract (a type that implements <c>IIntegrationEvent</c>) that is no job, or
/// of a type nested in one: a contract carries plain ids, which its consumer turns into its own typed ids (02 §3 as amended
/// 2026-12-18). A type nested in a job keeps the rule of any other type.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class RawGuidIdAnalyzer : DiagnosticAnalyzer
{
    private const string TypedIdTypeName = "YAF.Core.Ids.ITypedId`1";
    private const string IntegrationEventTypeName = "YAF.Core.Messaging.IIntegrationEvent";
    private const string JobTypeName = "YAF.Application.Jobs.IJob";

    public static readonly DiagnosticDescriptor RawGuidId = new(
        "YAF2009",
        "Raw Guid id parameter",
        "The parameter '{0}' of '{1}' is a raw Guid; use a typed id",
        "YAF.Ids",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A raw Guid lets the id of one aggregate be passed where another's is expected. Declare a typed id with [TypedId]. A job is reported whatever the accessibility of the job or the member. An integration event contract that is no job, and a type nested in one, carries plain ids and is not reported.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [RawGuidId];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var guid = start.Compilation.GetTypeByMetadataName("System.Guid");
            var typedId = start.Compilation.GetTypeByMetadataName(TypedIdTypeName);
            var integrationEvent = start.Compilation.GetTypeByMetadataName(IntegrationEventTypeName);
            var job = start.Compilation.GetTypeByMetadataName(JobTypeName);
            if (guid is null || typedId is null || integrationEvent is null)
            {
                return;
            }

            start.RegisterSymbolAction(
                symbol => Analyze(symbol, guid, typedId, integrationEvent, job), SymbolKind.Method, SymbolKind.Property);
        });
    }

    private static void Analyze(
        SymbolAnalysisContext context,
        INamedTypeSymbol guid,
        INamedTypeSymbol typedId,
        INamedTypeSymbol integrationEvent,
        INamedTypeSymbol? job)
    {
        var member = context.Symbol;
        var parameters = member switch
        {
            // Accessors are skipped: an indexer's parameters are reported once, on the indexer.
            IMethodSymbol { AssociatedSymbol: null } method when !IsTypedIdFrom(method, typedId) => method.Parameters,
            IPropertySymbol { IsIndexer: true } indexer => indexer.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };

        if (parameters.IsEmpty
            || member.IsImplicitlyDeclared
            || !(Implements(member.ContainingType, job) || IsVisible(member, integrationEvent)))
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            if (IsIdName(parameter.Name) && IsGuid(parameter.Type, guid))
            {
                context.ReportDiagnostic(Diagnostic.Create(RawGuidId, parameter.Locations[0], parameter.Name, member.ToDisplayString()));
            }
        }
    }

    private static bool IsIdName(string name) => name == "id" || name.EndsWith("Id", StringComparison.Ordinal);

    private static bool IsGuid(ITypeSymbol type, INamedTypeSymbol guid) =>
        SymbolEqualityComparer.Default.Equals(type, guid)
        || (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            && SymbolEqualityComparer.Default.Equals(nullable.TypeArguments[0], guid));

    // The static From of a type that implements ITypedId<TSelf> for itself.
    private static bool IsTypedIdFrom(IMethodSymbol method, INamedTypeSymbol typedId) =>
        method is { Name: "From", IsStatic: true }
        && method.ContainingType.AllInterfaces.Any(contract =>
            SymbolEqualityComparer.Default.Equals(contract.OriginalDefinition, typedId)
            && SymbolEqualityComparer.Default.Equals(contract.TypeArguments[0], method.ContainingType));

    // Public or protected, in a type that is visible outside its assembly and is neither an integration event contract nor nested
    // in one.
    private static bool IsVisible(ISymbol member, INamedTypeSymbol integrationEvent)
    {
        for (var symbol = member; symbol is not null and not INamespaceSymbol; symbol = symbol.ContainingType)
        {
            if (symbol is INamedTypeSymbol type && Implements(type, integrationEvent))
            {
                return false;
            }

            if (symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol? contract) =>
        contract is not null && type.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate, contract));
}
