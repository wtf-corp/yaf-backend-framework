using ArchUnitNET.Domain;
using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing.Architecture;

/// <summary>
/// The rules of <c>15</c> §4 about the shape of the classes an assembly declares: 3 (aggregate roots and domain events) and 4 (handlers,
/// validators, repositories and middleware). Each returns its violations as text, ordered by class and member name. A class is recognised
/// by the YAF contract it implements, also through a base class; a repository, for which YAF has no contract, by a name ending in
/// <c>Repository</c>. Abstract classes, which are bases, are not handlers, validators, repositories, middleware or domain events.
/// </summary>
internal static class ShapeRules
{
    private const string AggregateRoot = "YAF.Domain.IAggregateRoot";
    private const string DomainEvent = "YAF.Domain.Events.IDomainEvent";
    private const string Middleware = "YAF.Application.Pipeline.IRequestMiddleware`2";

    // The contracts of the request, stream query, domain event and integration event handlers and the validators of rule 4.
    private static readonly string[] s_internalSealedContracts =
    [
        "YAF.Application.IRequestHandler`2", "YAF.Application.IStreamQueryHandler`2", "YAF.Application.IDomainEventHandler`1",
        "YAF.Application.Messaging.IIntegrationEventHandler`1", "YAF.Application.Validation.IValidator`1",
    ];

    // YAF's own packages, whose middleware rule 4 leaves out. A package added to YAF is added here before it may carry public middleware.
    private static readonly HashSet<string> s_yafPackages =
    [
        "YAF.Analyzers", "YAF.Application", "YAF.Core", "YAF.Domain", "YAF.Http", "YAF.Http.MinimalApis", "YAF.Infrastructure",
        "YAF.Persistence.EfCore", "YAF.Persistence.EfCore.PostgreSql", "YAF.Testing", "YAF.Testing.Integration",
    ];

    // The irregular past participles an event's name may end in; a regular one ends in "ed".
    private static readonly string[] s_irregularPastTense =
    [
        "Begun", "Bought", "Brought", "Built", "Chosen", "Done", "Drawn", "Found", "Given", "Held", "Kept", "Known", "Left", "Lost", "Made",
        "Met", "Paid", "Put", "Read", "Reset", "Run", "Sent", "Set", "Shown", "Shut", "Sold", "Spent", "Split", "Taken", "Told", "Withdrawn",
        "Won", "Written",
    ];

    /// <summary>Rule 3: an aggregate root, a class implementing <c>IAggregateRoot</c>, has no public constructor and no public setter.</summary>
    public static IEnumerable<string> Aggregates(ArchUnitArchitecture architecture) =>
        from type in Ordered(architecture)
        where Implements(type, AggregateRoot)
        let constructor = type.Constructors.Where(constructor => constructor.Visibility == Visibility.Public).Take(1)
            .Select(_ => $"{type.FullName} has a public constructor")
        let setters = type.Members.OfType<PropertyMember>().Where(property => property.SetterVisibility == Visibility.Public)
            .OrderBy(property => property.Name, StringComparer.Ordinal).Select(property => $"{type.FullName}.{property.Name} has a public setter")
        from subject in constructor.Concat(setters)
        select $"{subject}: an aggregate root has no public constructor and no public setter.";

    /// <summary>
    /// Rule 3: a domain event, a class implementing <c>IDomainEvent</c>, is a record whose name ends in a past-tense verb, judged by an
    /// <c>ed</c> ending or a short list of irregular forms, and no field or property of it, inherited ones included, has an aggregate root
    /// type, alone or as a type argument.
    /// </summary>
    public static IEnumerable<string> DomainEvents(ArchUnitArchitecture architecture) =>
        from type in Ordered(architecture)
        where type.IsAbstract != true && Implements(type, DomainEvent)
        let name = NameOf(type)
        let record = type.IsRecord == true ? [] : new[] { $"{type.FullName} is not a record" }
        let pastTense = name.EndsWith("ed", StringComparison.Ordinal) || s_irregularPastTense.Any(form => name.EndsWith(form, StringComparison.Ordinal))
            ? []
            : new[] { $"{type.FullName} is not named with a past-tense verb" }

        // The fields and properties are the members with a type; a compiler-generated backing field is left to its property.
        let aggregates = type.MembersIncludingInherited
            .Where(member => member is ITypeInstance<IType> typed && !member.IsCompilerGenerated && HasAggregateType(typed))
            .OrderBy(member => member.Name, StringComparer.Ordinal).Select(member => $"{type.FullName}.{member.Name} has an aggregate type")
        from subject in record.Concat(pastTense).Concat(aggregates)
        select $"{subject}: a domain event is a record, named with a past-tense verb, that carries no aggregate type.";

    /// <summary>
    /// Rule 4: a handler, validator, repository or middleware class is <c>internal sealed</c>. Middleware in one of YAF's own packages is left
    /// out: YAF's own middleware is public, so that an app can name it when it orders its pipeline (<c>04</c> §3). An app's assembly whose
    /// name starts with <c>YAF.</c> is not one of them.
    /// </summary>
    public static IEnumerable<string> InternalSealed(ArchUnitArchitecture architecture) =>
        from type in Ordered(architecture)
        where type.IsAbstract != true
            && (s_internalSealedContracts.Any(contract => Implements(type, contract))
                || NameOf(type).EndsWith("Repository", StringComparison.Ordinal)
                || (Implements(type, Middleware) && !s_yafPackages.Contains(type.Assembly.Name)))
            && (type.Visibility != Visibility.Internal || type.IsSealed != true)
        let shape = VisibilityStrings.ToString(type.Visibility) + (type.IsSealed == true ? " sealed" : string.Empty)
        select $"{type.FullName} is {shape}: handlers, validators, repositories and middleware are internal sealed.";

    private static IEnumerable<Class> Ordered(ArchUnitArchitecture architecture) =>
        architecture.Classes.OrderBy(type => type.FullName, StringComparer.Ordinal);

    // The interfaces a type implements include those of its base classes.
    private static bool Implements(IType type, string contract) =>
        type.ImplementedInterfaces.Any(implemented => implemented.FullName == contract);

    private static bool HasAggregateType(ITypeInstance<IType> typed) =>
        typed.Type.FullName == AggregateRoot || Implements(typed.Type, AggregateRoot) || typed.GenericArguments.Any(HasAggregateType);

    // The name without the declaring type, the namespace and the number of type parameters.
    private static string NameOf(Class type) => type.Name.Split('`')[0];
}
