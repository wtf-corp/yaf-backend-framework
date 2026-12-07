using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF2008</c> on a <c>[StoredInClear]</c> whose member is classified <c>[SensitivePersonalData]</c> or <c>[SecretData]</c>, on
/// itself or on its type, or that gives no reason (05 §6, "Stored in clear by decision"; 02 §11; 11 §2). The classifications of the member
/// and of its type add up, as for the protected storage shape. Only in a compilation that references YAF.Core.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class StoredInClearAnalyzer : DiagnosticAnalyzer
{
    private const string StoredInClearName = "YAF.Core.Classification.StoredInClearAttribute";

    private const string SensitivePersonalName = "YAF.Core.Classification.SensitivePersonalDataAttribute";

    private const string SecretName = "YAF.Core.Classification.SecretDataAttribute";

    public static readonly DiagnosticDescriptor StoredInClear = new(
        "YAF2008",
        "Member cannot be stored in clear",
        "'{0}' cannot be stored in clear: {1}",
        "YAF.Mementos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "[StoredInClear] keeps a [PersonalData] member unencrypted so that the store can sort or search it, and its reason is listed "
            + "in the data inventory. Sensitive personal data and secrets are always encrypted; remove the attribute, or give the reason.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [StoredInClear];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var storedInClear = start.Compilation.GetTypeByMetadataName(StoredInClearName);
            var sensitivePersonal = start.Compilation.GetTypeByMetadataName(SensitivePersonalName);
            var secret = start.Compilation.GetTypeByMetadataName(SecretName);
            if (storedInClear is null || sensitivePersonal is null || secret is null)
            {
                return;
            }

            start.RegisterSymbolAction(
                symbol => Analyze(symbol, storedInClear, sensitivePersonal, secret),
                SymbolKind.Property,
                SymbolKind.Field);
        });
    }

    private static void Analyze(
        SymbolAnalysisContext context,
        INamedTypeSymbol storedInClear,
        INamedTypeSymbol sensitivePersonal,
        INamedTypeSymbol secret)
    {
        var member = context.Symbol;
        var marker = member.GetAttributes().FirstOrDefault(attribute => Is(attribute, storedInClear));
        if (marker is null)
        {
            return;
        }

        var type = member switch
        {
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null,
        };

        var classifications = member.GetAttributes().Concat(Underlying(type)?.GetAttributes() ?? []).ToList();
        var problem = classifications.Any(attribute => Is(attribute, secret)) ? "it is secret data"
            : classifications.Any(attribute => Is(attribute, sensitivePersonal)) ? "it is sensitive personal data"
            : HasReason(marker) ? null
            : "it has no reason";
        if (problem is null)
        {
            return;
        }

        var location = marker.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? member.Locations[0];
        context.ReportDiagnostic(Diagnostic.Create(StoredInClear, location, member.Name, problem));
    }

    // A nullable value type is classified by its underlying type.
    private static ITypeSymbol? Underlying(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    private static bool HasReason(AttributeData marker) =>
        marker.ConstructorArguments.Length == 1 && marker.ConstructorArguments[0].Value is string reason && !string.IsNullOrWhiteSpace(reason);

    private static bool Is(AttributeData attribute, INamedTypeSymbol type) =>
        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, type);
}
