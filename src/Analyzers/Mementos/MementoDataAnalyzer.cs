using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF2010</c> on a <c>[MementoData]</c> class that <see cref="MementoDataGenerator"/> cannot complete (02 §12 item 3): one
/// that is not <c>partial</c>; one that implements no memento interface, an interface deriving from <c>IEntityMemento</c>, or more than
/// one; and, once for each child memento interface, one whose memento interface has a child collection or factory of a child memento
/// interface that no <c>[MementoData]</c> class of the compilation implements. A child member the class implements itself, in its other
/// partial part, needs no such class. Only in a compilation that has YAF.Persistence.EfCore's <c>MementoDataAttribute</c>.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class MementoDataAnalyzer : DiagnosticAnalyzer
{
    public static readonly DiagnosticDescriptor InvalidMementoData = new(
        "YAF2010",
        "Invalid memento data class",
        "The memento data class '{0}' {1}",
        "YAF.Mementos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The generator emits the members of a [MementoData] class from its memento interface. Declare the class partial, "
            + "let it implement exactly one interface deriving from IEntityMemento, and give each child memento interface its own "
            + "[MementoData] class in the same project.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [InvalidMementoData];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var attribute = start.Compilation.GetTypeByMetadataName(MementoDataGenerator.AttributeName);
            if (attribute is null)
            {
                return;
            }

            var classes = new ConcurrentBag<INamedTypeSymbol>();
            start.RegisterSymbolAction(symbol => Collect(symbol, attribute, classes), SymbolKind.NamedType);
            start.RegisterCompilationEndAction(end => Report(end, classes));
        });
    }

    private static void Collect(SymbolAnalysisContext context, INamedTypeSymbol attribute, ConcurrentBag<INamedTypeSymbol> classes)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.GetAttributes().Any(applied => SymbolEqualityComparer.Default.Equals(applied.AttributeClass, attribute)))
        {
            classes.Add(type);
        }
    }

    private static void Report(CompilationAnalysisContext context, ConcurrentBag<INamedTypeSymbol> classes)
    {
        // The memento interfaces that have a data class, for the child members of the others.
        var covered = new HashSet<INamedTypeSymbol>(classes.SelectMany(Mementos), SymbolEqualityComparer.Default);
        foreach (var type in classes)
        {
            var mementos = Mementos(type);
            var problems = !IsPartial(type, context.CancellationToken) ? ["is not partial"]
                : mementos.Count == 0 ? ["implements no memento interface"]
                : mementos.Count > 1 ? [$"implements more than one memento interface: '{string.Join("', '", Names(mementos))}'"]
                : Names(MissingChildren(type, mementos[0], covered))
                    .Select(static child => $"needs a [MementoData] class for the child memento interface '{child}'");
            foreach (var problem in problems)
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidMementoData, type.Locations[0], type.ToDisplayString(), problem));
            }
        }
    }

    // The memento interfaces the class names, as the generator finds them.
    private static List<INamedTypeSymbol> Mementos(INamedTypeSymbol type) =>
        type.Interfaces.Where(static contract => MementoDataGenerator.Is(contract, MementoDataGenerator.EntityMemento)).ToList();

    private static bool IsPartial(INamedTypeSymbol type, CancellationToken cancellationToken) =>
        type.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration
            && declaration.Modifiers.Any(SyntaxKind.PartialKeyword));

    // The children of the collections and factories the class does not implement, generated or hand-written, that have no data class.
    private static IEnumerable<INamedTypeSymbol> MissingChildren(INamedTypeSymbol type, INamedTypeSymbol memento, HashSet<INamedTypeSymbol> covered) =>
        memento.AllInterfaces.Insert(0, memento)
            .SelectMany(static contract => contract.GetMembers())
            .Where(member => !member.IsStatic && type.FindImplementationForInterfaceMember(member) is null)
            .Select(Child)
            .OfType<INamedTypeSymbol>()
            .Where(child => !covered.Contains(child))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    // The child memento interface of a collection, IList<Child.IMemento>, or of a factory, Child.IMemento NewChild(); null for others.
    private static INamedTypeSymbol? Child(ISymbol member) => member switch
    {
        IPropertySymbol { IsIndexer: false, Type: INamedTypeSymbol { ConstructedFrom.SpecialType: SpecialType.System_Collections_Generic_IList_T } list }
            => MementoDataGenerator.Child(list.TypeArguments[0]),
        IMethodSymbol { MethodKind: MethodKind.Ordinary, Parameters.IsEmpty: true, IsGenericMethod: false } method
            => MementoDataGenerator.Child(method.ReturnType),
        _ => null,
    };

    private static IEnumerable<string> Names(IEnumerable<INamedTypeSymbol> contracts) =>
        contracts.Select(static contract => contract.ToDisplayString()).OrderBy(static name => name, StringComparer.Ordinal);
}
