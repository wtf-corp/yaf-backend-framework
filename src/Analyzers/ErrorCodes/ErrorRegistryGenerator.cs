using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace YAF.Analyzers.ErrorCodes;

/// <summary>
/// Emits, in a compilation with a valid <c>YafServiceCode</c> and at least one error catalogue field, the assembly's
/// <c>[assembly: YafService(…)]</c> and the file-local <c>YAF.Generated.YafErrorRegistry</c> it names, which lists every catalogue
/// field in declaration order (03 §2.1), so that the catalogue is read without a scan. The descriptors are read from the fields at run time;
/// a field of type <c>Error</c> is listed as a descriptor with its message as the template (plan 0016, Q3). A field the registry cannot
/// name (a field that is not public or internal, a private catalogue, or one inside a generic type) is left out and reported as <c>YAF3005</c>. Being file-local, the
/// registry is reached only through the attribute and is invisible to every other assembly, so that a friend assembly with its own catalogue
/// does not clash with it.
/// </summary>
[Generator(LanguageNames.CSharp)]
internal sealed class ErrorRegistryGenerator : IIncrementalGenerator
{
    public static readonly DiagnosticDescriptor UnlistedField = new(
        "YAF3005",
        "Error registry cannot list a catalogue field",
        "The error registry cannot list the catalogue field '{0}'; make the field and its catalogue public or internal, outside a generic type",
        "YAF.Errors",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The generated error registry names each catalogue field. A field that is not public or internal, a field of a private catalogue and a field "
            + "of a catalogue inside a generic type cannot be named and would be missing from the error catalogue.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var serviceCode = context.AnalyzerConfigOptionsProvider.Select(
            static (provider, _) => ErrorCodeNaming.ServiceCode(provider.GlobalOptions));

        var fields = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is FieldDeclarationSyntax declaration && declaration.Modifiers.Any(SyntaxKind.StaticKeyword),
                static (syntax, token) => ToFields(syntax, token))
            .SelectMany(static (fields, _) => fields)
            .Collect();

        context.RegisterSourceOutput(fields.Combine(serviceCode), static (output, input) => Emit(output, input.Left, input.Right));
    }

    private static ImmutableArray<CatalogueField> ToFields(GeneratorSyntaxContext syntax, CancellationToken token)
    {
        var declaration = (FieldDeclarationSyntax)syntax.Node;
        var model = syntax.SemanticModel;
        var fields = ImmutableArray.CreateBuilder<CatalogueField>();
        foreach (var variable in declaration.Declaration.Variables)
        {
            if (model.GetDeclaredSymbol(variable, token) is IFieldSymbol { IsStatic: true } field
                && field.Type.ToDisplayString() is var fieldType
                && (fieldType == ErrorCodeNaming.DescriptorTypeName || fieldType == ErrorCodeNaming.ErrorTypeName)
                && field.ContainingType.AllInterfaces.Any(static type => type.ToDisplayString() == ErrorCodeNaming.CatalogueTypeName))
            {
                var nameable = model.Compilation.IsSymbolAccessibleWithin(field, model.Compilation.Assembly)
                    && !IsInGenericType(field.ContainingType);
                fields.Add(new CatalogueField(
                    field.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    FullName(field.ContainingType),
                    field.Name,
                    fieldType == ErrorCodeNaming.ErrorTypeName,
                    field.ToDisplayString(),
                    nameable ? null : variable.Identifier.GetLocation()));
            }
        }

        return fields.ToImmutable();
    }

    private static bool IsInGenericType(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    // The name Type.FullName gives: the namespace, then the containing types outermost first, joined with '+'.
    private static string FullName(INamedTypeSymbol type)
    {
        var name = type.MetadataName;
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            name = outer.MetadataName + "+" + name;
        }

        return type.ContainingNamespace.IsGlobalNamespace ? name : type.ContainingNamespace.ToDisplayString() + "." + name;
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<CatalogueField> fields, string? serviceCode)
    {
        if (serviceCode is null || !ErrorCodeNaming.IsValidServiceCode(serviceCode))
        {
            return;
        }

        var entries = new StringBuilder();
        foreach (var field in fields)
        {
            if (field.UnnameableAt is not null)
            {
                output.ReportDiagnostic(Diagnostic.Create(UnlistedField, field.UnnameableAt, field.DisplayName));
                continue;
            }

            var access = field.TypeExpression + "." + field.Name;
            entries.Append("                new global::YAF.Core.Results.ErrorRegistration(")
                .Append(field.IsError
                    ? $"new global::YAF.Core.Results.ErrorDescriptor({access}.Code, {access}.Kind, {access}.Message)"
                    : access)
                .Append(", ")
                .Append(SymbolDisplay.FormatLiteral(field.FullName, quote: true)).Append(", ")
                .Append(SymbolDisplay.FormatLiteral(field.Name, quote: true)).AppendLine("),");
        }

        if (entries.Length == 0)
        {
            return;
        }

        output.AddSource("YAF.ErrorRegistry.g.cs", $$"""
            // <auto-generated/>
            #nullable enable
            [assembly: global::YAF.Core.Results.YafService({{SymbolDisplay.FormatLiteral(serviceCode, quote: true)}}, typeof(global::YAF.Generated.YafErrorRegistry))]

            namespace YAF.Generated
            {
                file sealed class YafErrorRegistry : global::YAF.Core.Results.IErrorRegistry
                {
                    public global::System.Collections.Generic.IReadOnlyList<global::YAF.Core.Results.ErrorRegistration> Errors { get; } =
                        new global::YAF.Core.Results.ErrorRegistration[]
                        {
            {{entries}}            };
                }
            }

            """);
    }

    // UnnameableAt is the location of a field the registry cannot name, or null for a field it lists.
    private sealed record CatalogueField(
        string TypeExpression, string FullName, string Name, bool IsError, string DisplayName, Location? UnnameableAt);
}
