using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Reports <c>YAF5001</c> on a read of the stored text of a protected member (<c>x.EmailProtected</c>, a <c>…Protected</c> property of a
/// <c>[MementoData]</c> class) in the selector of a <c>Queryable.Select</c> whose query is not materialised by
/// <c>ToUnprotectedListAsync</c> or <c>FirstOrDefaultUnprotectedAsync</c>, called on it directly or after further query operators; and on one
/// that is, when the read does not fill a member of the row marked <c>[Protected]</c> (05 §6, Read models; 09 §11; ADR-0011). Any other way
/// returns ciphertext. A read outside a selector, as in a filter, projects nothing. Applies to test code too: a test that checks the stored
/// text reads it with SQL. Only in a compilation that references YAF.Persistence.EfCore.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
internal sealed class ProtectedColumnAnalyzer : DiagnosticAnalyzer
{
    private const string StoredSuffix = "Protected";

    private const string ProtectedDataName = "YAF.Application.Security.Protection.IProtectedData";

    private const string ProtectedName = "YAF.Persistence.EfCore.Protection.ProtectedAttribute";

    private const string HelpersName = "YAF.Persistence.EfCore.Protection.UnprotectedQueryableExtensions";

    private const string NoHelper =
        "materialise the query with ToUnprotectedListAsync or FirstOrDefaultUnprotectedAsync, which return the clear value";

    private const string NoProtectedMember = "fill a member of the row marked [Protected] with it";

    public static readonly DiagnosticDescriptor UnprotectedRead = new(
        "YAF5001",
        "Protected column read without the unprotecting helper",
        "'{0}' is the stored text of a protected member: {1}",
        "YAF.Mementos",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "A protected member is stored as ciphertext. A read model selects it into a row member marked [Protected] and runs the "
            + "query with ToUnprotectedListAsync or FirstOrDefaultUnprotectedAsync, which replace the stored text with the clear value. "
            + "Materialised any other way, the row holds ciphertext.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [UnprotectedRead];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var compilation = start.Compilation;
            var mementoData = compilation.GetTypeByMetadataName(MementoDataGenerator.AttributeName);
            var protectedData = compilation.GetTypeByMetadataName(ProtectedDataName);
            var marker = compilation.GetTypeByMetadataName(ProtectedName);
            var helpers = compilation.GetTypeByMetadataName(HelpersName);
            var queryable = compilation.GetTypeByMetadataName("System.Linq.Queryable");
            var query = compilation.GetTypeByMetadataName("System.Linq.IQueryable`1");
            if (mementoData is null || protectedData is null || marker is null || helpers is null || queryable is null || query is null)
            {
                return;
            }

            var types = new Types(mementoData, protectedData, marker, helpers, queryable, query);
            start.RegisterOperationAction(operation => Analyze(operation, types), OperationKind.PropertyReference);
        });
    }

    private static void Analyze(OperationAnalysisContext context, Types types)
    {
        var read = (IPropertyReferenceOperation)context.Operation;
        if (!IsStoredText(read.Property, types)
            || Lambda(read) is not { } lambda
            || Select(lambda, types) is not { } select)
        {
            return;
        }

        var problem = !MaterialisedByHelper(select, types) ? NoHelper
            : FillsProtectedMember(read, lambda, select.TargetMethod.TypeArguments[1], types) ? null
            : NoProtectedMember;
        if (problem is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(UnprotectedRead, read.Syntax.GetLocation(), read.Property.Name, problem));
        }
    }

    // The stored text of a protected member: a string property named …Protected of a [MementoData] class that implements IProtectedData, as
    // the generator writes it and the helpers recognise it.
    private static bool IsStoredText(IPropertySymbol property, Types types) =>
        property.Name.EndsWith(StoredSuffix, StringComparison.Ordinal)
        && property.Type.SpecialType == SpecialType.System_String
        && property.ContainingType is { } data
        && data.AllInterfaces.Contains(types.ProtectedData, SymbolEqualityComparer.Default)
        && data.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.MementoData));

    // The nearest lambda the read is in.
    private static IAnonymousFunctionOperation? Lambda(IOperation operation)
    {
        for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
        {
            if (parent is IAnonymousFunctionOperation lambda)
            {
                return lambda;
            }
        }

        return null;
    }

    // The Queryable.Select whose selector the lambda is; null for any other lambda, such as a filter's.
    private static IInvocationOperation? Select(IAnonymousFunctionOperation lambda, Types types)
    {
        var parent = lambda.Parent;
        while (parent is IDelegateCreationOperation or IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent is IArgumentOperation { Parent: IInvocationOperation invocation }
            && invocation.TargetMethod.Name == "Select"
            && SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.ContainingType, types.Queryable)
                ? invocation
                : null;
    }

    // Whether the query the Select returns reaches one of the helpers as their receiver, directly or through further query operators. Kept
    // in a variable, returned or materialised in any other way, it does not.
    private static bool MaterialisedByHelper(IInvocationOperation select, Types types)
    {
        IOperation current = select;
        while (true)
        {
            var parent = current.Parent;
            while (parent is IConversionOperation { IsImplicit: true })
            {
                parent = parent.Parent;
            }

            if (parent is not IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation { TargetMethod.IsExtensionMethod: true } outer })
            {
                return false;
            }

            if (SymbolEqualityComparer.Default.Equals(outer.TargetMethod.ContainingType, types.Helpers))
            {
                return true;
            }

            if (!IsQuery(outer.Type, types))
            {
                return false;
            }

            current = outer;
        }
    }

    private static bool IsQuery(ITypeSymbol? type, Types types) =>
        type is INamedTypeSymbol named
        && (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, types.Query)
            || named.AllInterfaces.Any(candidate => SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, types.Query)));

    // Whether the read fills a member of the row marked [Protected]: a constructor argument of the row fills the member of the same name, in
    // any case, an initializer of the row the member it assigns. The helpers check the exact shape when they run.
    private static bool FillsProtectedMember(IOperation read, IAnonymousFunctionOperation lambda, ITypeSymbol row, Types types)
    {
        var child = read;
        for (var parent = read.Parent; parent is not null && parent != lambda; child = parent, parent = parent.Parent)
        {
            if (parent is IArgumentOperation { Parent: IObjectCreationOperation creation, Parameter: { } parameter })
            {
                return SymbolEqualityComparer.Default.Equals(creation.Type, row) && IsMarked(Member(row, parameter.Name), types);
            }

            if (parent is ISimpleAssignmentOperation { Parent: IObjectOrCollectionInitializerOperation { Parent: IObjectCreationOperation initialized } } assignment
                && assignment.Value == child)
            {
                return SymbolEqualityComparer.Default.Equals(initialized.Type, row)
                    && assignment.Target is IPropertyReferenceOperation target
                    && IsMarked(target.Property, types);
            }
        }

        return false;
    }

    private static IPropertySymbol? Member(ITypeSymbol row, string name)
    {
        for (var type = row; type is not null; type = type.BaseType)
        {
            if (type.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(
                    property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) is { } member)
            {
                return member;
            }
        }

        return null;
    }

    // [Protected] is inherited by an override.
    private static bool IsMarked(IPropertySymbol? property, Types types)
    {
        for (; property is not null; property = property.OverriddenProperty)
        {
            if (property.GetAttributes().Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, types.Marker)))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Types(
        INamedTypeSymbol MementoData,
        INamedTypeSymbol ProtectedData,
        INamedTypeSymbol Marker,
        INamedTypeSymbol Helpers,
        INamedTypeSymbol Queryable,
        INamedTypeSymbol Query);
}
