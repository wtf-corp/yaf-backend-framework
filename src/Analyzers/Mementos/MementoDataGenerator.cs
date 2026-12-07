using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace YAF.Analyzers.Mementos;

/// <summary>
/// Emits the generated part of every <c>[MementoData]</c> <c>partial</c> class that implements exactly one memento interface, an interface
/// deriving from <c>IEntityMemento</c> (02 §5, 05 §1): the base class, <c>AggregateData</c> when the interface derives from
/// <c>IAggregateMemento</c>, <c>OwnedEntityData</c> when it derives from <c>IOwnedEntityMemento</c>, none otherwise; and a settable
/// auto-property with the member's own type for every property of the interface and its base contracts that the base class does not
/// implement. A non-nullable reference type is initialized with <c>null!</c>; the restore of the memento sets it.
/// </summary>
/// <remarks>
/// <para>
/// A protected member (<see cref="ProtectedMembers"/>), <c>Email</c>, has the storage shape of 05 §6 instead: the mapped
/// <c>string? EmailProtected</c> for the stored text, the mapped <c>string? EmailHash</c> when the member is <c>[Searchable]</c>, and
/// <c>Email</c> with <c>[NotMapped]</c>, the clear value. <c>IDataSubjectOwnedMemento.IsErased</c> is <c>[NotMapped]</c> too. A class with
/// a protected member implements <c>IProtectedData</c>, which describes those members to the field protector
/// (<see cref="ProtectedMembers.Implementation"/>).
/// </para>
/// <para>
/// A child collection, <c>IList&lt;Seat.IMemento&gt; Seats { get; }</c>, becomes the mapped <c>List&lt;SeatData&gt; SeatRows</c> (the
/// child entity's name and <c>Rows</c>; the member's name and <c>Rows</c> when another collection has the same child, or when the child
/// interface is not nested in its entity) and an explicit implementation of <c>Seats</c> that is a view over the rows: adds and removes
/// pass through, an item of another type is an <see cref="InvalidCastException"/> (research §7 of plan 0013). A factory,
/// <c>Seat.IMemento NewSeat()</c>, returns a new <c>SeatData</c>. <c>SeatData</c> is the <c>[MementoData]</c> class of the child
/// interface in the same compilation; a child interface with none, or with more than one, gets no members, and the class does not compile
/// (<see cref="MementoDataAnalyzer"/> reports a child interface with none as <c>YAF2010</c>).
/// </para>
/// <para>
/// A member the developer declares in the class's other partial part, by name or as an explicit implementation, is not emitted. Only
/// top-level, non-generic classes are generated: a data class sits in the infrastructure's data model folder. A class that is not
/// <c>partial</c>, or that implements no memento interface or more than one, gets nothing and is reported as <c>YAF2010</c>.
/// </para>
/// </remarks>
[Generator(LanguageNames.CSharp)]
internal sealed class MementoDataGenerator : IIncrementalGenerator
{
    internal const string AttributeName = "YAF.Persistence.EfCore.MementoDataAttribute";

    internal const string EntityMemento = "YAF.Domain.Mementos.IEntityMemento";

    // The view behind each child collection, file-local so that it clashes with nothing in the namespace.
    private const string View = """

        file sealed class MementoRowView<TRow, TMemento>(global::System.Collections.Generic.List<TRow> rows) : global::System.Collections.Generic.IList<TMemento>
            where TRow : class, TMemento
            where TMemento : class
        {
            public int Count => rows.Count;

            public bool IsReadOnly => false;

            public TMemento this[int index]
            {
                get => rows[index];
                set => rows[index] = (TRow)value;
            }

            public void Add(TMemento item) => rows.Add((TRow)item);

            public void Clear() => rows.Clear();

            public bool Contains(TMemento item) => item is TRow row && rows.Contains(row);

            public void CopyTo(TMemento[] array, int arrayIndex)
            {
                foreach (var row in rows)
                {
                    array[arrayIndex++] = row;
                }
            }

            public global::System.Collections.Generic.IEnumerator<TMemento> GetEnumerator()
            {
                foreach (var row in rows)
                {
                    yield return row;
                }
            }

            global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

            public int IndexOf(TMemento item) => item is TRow row ? rows.IndexOf(row) : -1;

            public void Insert(int index, TMemento item) => rows.Insert(index, (TRow)item);

            public bool Remove(TMemento item) => item is TRow row && rows.Remove(row);

            public void RemoveAt(int index) => rows.RemoveAt(index);
        }

        """;

    // On a member no column holds: the clear value of a protected member, and the erased flag.
    private const string NotMapped = "    [global::System.ComponentModel.DataAnnotations.Schema.NotMapped]\n";

    private static readonly SymbolDisplayFormat s_typeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var parts = context.SyntaxProvider.ForAttributeWithMetadataName(
                AttributeName,
                static (node, _) => node is ClassDeclarationSyntax
                {
                    Parent: BaseNamespaceDeclarationSyntax or CompilationUnitSyntax,
                    TypeParameterList: null,
                } declaration && declaration.Modifiers.Any(SyntaxKind.PartialKeyword),
                static (attributeContext, _) => ToPart((INamedTypeSymbol)attributeContext.TargetSymbol, attributeContext.SemanticModel.Compilation))
            .Where(static part => part is not null)
            .Select(static (part, _) => part!);

        // The data class of every memento interface, for the child collections and factories of the others.
        var dataClasses = parts.Select(static (part, _) => new DataClass(part.Memento, part.Data)).Collect();

        context.RegisterSourceOutput(
            parts.Combine(dataClasses),
            static (production, pair) => production.AddSource(pair.Left.HintName, Render(pair.Left, pair.Right)));
    }

    private static Part? ToPart(INamedTypeSymbol type, Compilation compilation)
    {
        var mementos = type.Interfaces.Where(contract => Is(contract, EntityMemento)).ToList();
        if (mementos.Count != 1)
        {
            return null;
        }

        var memento = mementos[0];
        var baseName = Is(memento, "YAF.Domain.Mementos.IAggregateMemento") ? "YAF.Persistence.EfCore.AggregateData"
            : Is(memento, "YAF.Domain.Mementos.IOwnedEntityMemento") ? "YAF.Persistence.EfCore.OwnedEntityData"
            : null;
        var baseType = baseName is null ? null : compilation.GetTypeByMetadataName(baseName);

        var names = new HashSet<string>(StringComparer.Ordinal);
        var properties = new StringBuilder();
        var collections = new List<(IPropertySymbol Property, INamedTypeSymbol Child)>();
        var factories = ImmutableArray.CreateBuilder<Factory>();
        var protectedMembers = new List<IPropertySymbol>();
        foreach (var member in memento.AllInterfaces.Insert(0, memento).SelectMany(contract => contract.GetMembers()))
        {
            if (member is not (IPropertySymbol { IsIndexer: false } or IMethodSymbol { MethodKind: MethodKind.Ordinary })
                || member.IsStatic
                || baseType?.FindImplementationForInterfaceMember(member) is not null
                || type.FindImplementationForInterfaceMember(member) is not null
                || !type.GetMembers(member.Name).IsEmpty
                || !names.Add(member.Name))
            {
                continue;
            }

            if (member is IMethodSymbol method)
            {
                if (method is { Parameters.IsEmpty: true, IsGenericMethod: false } && Child(method.ReturnType) is { } created)
                {
                    factories.Add(new Factory(method.Name, created.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                }

                continue;
            }

            var property = (IPropertySymbol)member;
            if (property.Type is INamedTypeSymbol { ConstructedFrom.SpecialType: SpecialType.System_Collections_Generic_IList_T } list
                && Child(list.TypeArguments[0]) is { } child)
            {
                collections.Add((property, child));
                continue;
            }

            // "\n" rather than AppendLine, so that the generated text is the same on every operating system.
            var isProtected = ProtectedMembers.IsProtected(property);
            if (isProtected)
            {
                protectedMembers.Add(property);
                properties.Append("    /// <summary>The stored text of <c>").Append(property.Name).Append("</c>, which EF Core maps.</summary>\n")
                    .Append("    public string? ").Append(property.Name).Append("Protected { get; set; }\n");
                if (ProtectedMembers.IsSearchable(property))
                {
                    properties.Append("    /// <summary>The lookup hash of <c>").Append(property.Name).Append("</c>, which EF Core maps.</summary>\n")
                        .Append("    public string? ").Append(property.Name).Append("Hash { get; set; }\n");
                }
            }

            var initializer = property.Type.IsReferenceType && property.NullableAnnotation != NullableAnnotation.Annotated ? " = null!;" : string.Empty;
            properties.Append("    /// <inheritdoc/>\n")
                .Append(isProtected || ProtectedMembers.IsErasedFlag(property) ? NotMapped : string.Empty)
                .Append("    public ").Append(property.Type.ToDisplayString(s_typeFormat)).Append(' ').Append(property.Name)
                .Append(" { get; set; }").Append(initializer).Append('\n');
        }

        var children = collections.Select(collection => new Collection(
                collection.Property.ContainingType.ToDisplayString(s_typeFormat),
                collection.Property.Name,
                RowsName(collection.Property, collection.Child, collections),
                collection.Child.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))
            .ToImmutableArray();

        var namespaceLine = type.ContainingNamespace.IsGlobalNamespace ? string.Empty : $"namespace {type.ContainingNamespace.ToDisplayString()};";
        var bases = new List<string>();
        if (baseName is not null)
        {
            bases.Add($"global::{baseName}");
        }

        if (protectedMembers.Count > 0)
        {
            bases.Add(ProtectedMembers.Interface);
            properties.Append(ProtectedMembers.Implementation(memento, protectedMembers));
        }

        var baseList = bases.Count == 0 ? string.Empty : $" : {string.Join(", ", bases)}";
        return new Part(
            $"{type.ToDisplayString()}.MementoData.g.cs",
            memento.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            namespaceLine,
            $"{type.Name}{baseList}",
            properties.ToString(),
            protectedMembers.Count > 0 ? ProtectedMembers.Restore : string.Empty,
            children,
            factories.ToImmutable());
    }

    private static string Render(Part part, ImmutableArray<DataClass> dataClasses)
    {
        var data = dataClasses.GroupBy(dataClass => dataClass.Memento)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().Data, StringComparer.Ordinal);

        var members = new StringBuilder(part.Properties);
        var view = string.Empty;
        foreach (var collection in part.Collections.Where(collection => data.ContainsKey(collection.Child)))
        {
            var childData = data[collection.Child];
            members.Append("    /// <summary>The rows behind <c>").Append(collection.Name).Append("</c>, which EF Core maps.</summary>\n")
                .Append("    public global::System.Collections.Generic.List<").Append(childData).Append("> ").Append(collection.Rows).Append(" { get; } = [];\n")
                .Append("    /// <inheritdoc/>\n")
                .Append("    global::System.Collections.Generic.IList<").Append(collection.Child).Append("> ")
                .Append(collection.Contract).Append('.').Append(collection.Name)
                .Append(" => new MementoRowView<").Append(childData).Append(", ").Append(collection.Child).Append(">(").Append(collection.Rows).Append(");\n");
            view = View;
        }

        foreach (var factory in part.Factories.Where(factory => data.ContainsKey(factory.Child)))
        {
            members.Append("    /// <inheritdoc/>\n")
                .Append("    public ").Append(factory.Child).Append(' ').Append(factory.Name).Append("() => new ").Append(data[factory.Child]).Append("();\n");
        }

        return $$"""
            // <auto-generated/>
            #nullable enable

            {{part.Namespace}}

            partial class {{part.Declaration}}
            {
            {{members}}}
            {{view}}{{part.Helpers}}
            """;
    }

    // The child entity's name, or the member's when another collection has the same child or the interface is not nested in an entity.
    private static string RowsName(IPropertySymbol property, INamedTypeSymbol child, List<(IPropertySymbol Property, INamedTypeSymbol Child)> collections)
    {
        var shared = collections.Count(other => SymbolEqualityComparer.Default.Equals(other.Child, child)) > 1;
        return (shared ? property.Name : child.ContainingType?.Name ?? property.Name) + "Rows";
    }

    // The child memento interface the type is, or null.
    internal static INamedTypeSymbol? Child(ITypeSymbol type) =>
        type is INamedTypeSymbol { TypeKind: TypeKind.Interface } contract && Is(contract, EntityMemento) ? contract : null;

    // Whether the interface is the named one or derives from it.
    internal static bool Is(INamedTypeSymbol contract, string name) =>
        contract.ToDisplayString() == name || contract.AllInterfaces.Any(inherited => inherited.ToDisplayString() == name);

    private sealed record DataClass(string Memento, string Data);

    private sealed record Collection(string Contract, string Name, string Rows, string Child);

    private sealed record Factory(string Name, string Child);

    private sealed record Part(
        string HintName,
        string Memento,
        string Data,
        string Namespace,
        string Declaration,
        string Properties,
        string Helpers,
        ImmutableArray<Collection> Collections,
        ImmutableArray<Factory> Factories)
    {
        // By value, also the two arrays, so that the pipeline renders a class again only when its declaration changed.
        public bool Equals(Part? other) =>
            other is not null && HintName == other.HintName && Memento == other.Memento && Data == other.Data && Namespace == other.Namespace
            && Declaration == other.Declaration && Properties == other.Properties && Helpers == other.Helpers
            && Collections.SequenceEqual(other.Collections) && Factories.SequenceEqual(other.Factories);

        public override int GetHashCode() => HintName.GetHashCode();
    }
}
