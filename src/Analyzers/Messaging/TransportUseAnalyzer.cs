using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Messaging;

/// <summary>
/// Reports <c>YAF6001</c> on each use of <c>IMessageTransport</c> itself, by name or through <c>var</c>, and on each use of one of its
/// members (06 §1; ADR-0012). Nothing is published to a broker or read from it past the outbox and the consumer runtime. Four rules, and no
/// other, exempt a use: an assembly named exactly <c>YAF.Infrastructure</c> or <c>YAF.Testing.Integration</c>, or whose name starts with
/// <c>YAF.Messaging.</c>; a use inside a type that implements <c>IMessageTransport</c>; a use inside a type that derives from
/// <c>YAF.Testing.Integration.TransportConformance</c>; and an assembly that the referenced <c>YAF.Infrastructure</c> grants its internals.
/// The assembly rules go by simple name, so the diagnostic catches a mistake and is no boundary. Generated code is not reported.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class TransportUseAnalyzer : DiagnosticAnalyzer
{
    private const string TransportName = "YAF.Infrastructure.Messaging.Transports.IMessageTransport";
    private const string ConformanceName = "YAF.Testing.Integration.TransportConformance";
    private const string AdapterPrefix = "YAF.Messaging.";

    public static readonly DiagnosticDescriptor TransportUsed = new(
        "YAF6001",
        "Message transport used outside infrastructure and adapters",
        "'{0}' uses the message transport; publish through the outbox and consume through an integration event handler",
        "YAF.Messaging",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Only YAF.Infrastructure, a transport adapter and the transport's conformance tests use IMessageTransport. Application "
            + "code publishes integration events through the outbox and consumes them through integration event handlers; a test drives "
            + "messaging through factory.Messaging or MessagingOperations.");

    private static readonly string[] s_exemptAssemblies = ["YAF.Infrastructure", "YAF.Testing.Integration"];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [TransportUsed];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            var transport = compilation.GetTypeByMetadataName(TransportName);
            if (transport is null || IsExemptAssembly(compilation, transport))
            {
                return;
            }

            var conformance = compilation.GetTypeByMetadataName(ConformanceName);
            var names = transport.GetMembers().Select(member => member.Name).Append(transport.Name).Append("var").ToImmutableHashSet();
            start.RegisterSyntaxNodeAction(node => Analyze(node, transport, conformance, names), SyntaxKind.IdentifierName);
        });
    }

    private static bool IsExemptAssembly(Compilation compilation, INamedTypeSymbol transport)
    {
        var name = compilation.AssemblyName ?? string.Empty;
        return s_exemptAssemblies.Contains(name, StringComparer.Ordinal)
            || name.StartsWith(AdapterPrefix, StringComparison.Ordinal)
            || transport.ContainingAssembly.GivesAccessTo(compilation.Assembly);
    }

    private static void Analyze(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol transport,
        INamedTypeSymbol? conformance,
        ImmutableHashSet<string> names)
    {
        var identifier = (IdentifierNameSyntax)context.Node;
        if (!names.Contains(identifier.Identifier.ValueText)
            || !IsTransportUse(context.SemanticModel.GetSymbolInfo(identifier, context.CancellationToken).Symbol, transport))
        {
            return;
        }

        var types = identifier.Ancestors()
            .OfType<TypeDeclarationSyntax>()
            .Select(declaration => context.SemanticModel.GetDeclaredSymbol(declaration, context.CancellationToken))
            .OfType<INamedTypeSymbol>()
            .ToImmutableArray();
        if (types.Any(type => IsExemptType(type, transport, conformance)))
        {
            return;
        }

        var user = types.IsEmpty ? context.ContainingSymbol : types[0];
        context.ReportDiagnostic(Diagnostic.Create(TransportUsed, identifier.GetLocation(), user?.ToDisplayString() ?? string.Empty));
    }

    private static bool IsTransportUse(ISymbol? symbol, INamedTypeSymbol transport) => symbol switch
    {
        ITypeSymbol type => SymbolEqualityComparer.Default.Equals(type, transport),
        null => false,
        _ => SymbolEqualityComparer.Default.Equals(symbol.OriginalDefinition.ContainingType, transport),
    };

    private static bool IsExemptType(INamedTypeSymbol type, INamedTypeSymbol transport, INamedTypeSymbol? conformance)
    {
        if (type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract, transport)))
        {
            return true;
        }

        for (var current = type.BaseType; conformance is not null && current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, conformance))
            {
                return true;
            }
        }

        return false;
    }
}
