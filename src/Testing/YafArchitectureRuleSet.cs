using System.Reflection;
using YAF.Testing.Architecture;
using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing;

/// <summary>
/// The architecture rules of YAF over a set of assemblies, created by <see cref="YafArchitectureRules.For"/>. It checks that layers
/// reference only inner layers and nothing references an Api assembly, that domain assemblies reference only <c>YAF.Core</c>,
/// <c>YAF.Domain</c> and <c>System.*</c>, and that only test assemblies reference a <c>YAF.Testing</c> package. It also checks the shape of
/// the classes the assemblies declare: aggregate roots have no public constructor and no public setter; domain events are records named
/// with a past-tense verb that carry no aggregate type; handlers, validators, repositories and middleware are <c>internal sealed</c>; every request type carries exactly one authorization marker:
/// <c>[RequiresPermission]</c>, <c>[UserScoped]</c>, <c>[SystemOnly]</c> or <c>[AllowAnonymousRequest]</c>. Last, it checks the integration
/// event contracts (ADR-0048): no field or property of a contract, nor of a type nested in one, carries a typed id, and no type is both a
/// job and a contract.
/// </summary>
/// <remarks>
/// A layer is the last part of an assembly's name: <c>.Domain</c>, <c>.Application</c>, <c>.Infrastructure</c> or <c>.Api</c>, from the
/// inside out. A test assembly's name ends in <c>Tests</c>. Only references the compiled assembly records count: those whose types it uses.
/// A class is recognised by the YAF contract it implements, also through a base class (<c>IAggregateRoot</c>, <c>IDomainEvent</c>, the
/// handler interfaces, <c>IValidator&lt;T&gt;</c>, <c>IRequestMiddleware&lt;TRequest, TResult&gt;</c>, <c>IRequest&lt;TResult&gt;</c>,
/// <c>IStreamQuery&lt;TItem&gt;</c>), and a repository by a name ending
/// in <c>Repository</c>. A past-tense name ends in <c>ed</c> or in one of a short list of irregular forms. Abstract classes are bases and
/// are not checked as events, handlers, validators, repositories, middleware or requests. A contract is a type that implements
/// <c>IIntegrationEvent</c>, also through a base class; only the contracts are loaded, to read their members, and one that cannot be loaded
/// or read is a violation. Middleware in one of YAF's own packages may be public, so
/// that an app can name it when it orders its pipeline; an app assembly such as <c>YAF.Contoso</c> is checked like any other.
/// </remarks>
public sealed class YafArchitectureRuleSet
{
    private readonly ArchUnitArchitecture _architecture;
    private readonly IReadOnlyList<Assembly> _assemblies;

    internal YafArchitectureRuleSet(ArchUnitArchitecture architecture, IReadOnlyList<Assembly> assemblies)
    {
        _architecture = architecture;
        _assemblies = assemblies;
    }

    /// <summary>Asserts that the assemblies break no rule of the set.</summary>
    /// <exception cref="YafAssertionException">A rule is broken: the message lists every violation, one per line, as <see cref="Violations"/>
    /// returns them.</exception>
    public void Check()
    {
        var violations = Violations();
        if (violations.Count > 0)
        {
            throw new YafAssertionException($"Architecture rule violations ({violations.Count}):\n" + string.Join('\n', violations));
        }
    }

    /// <summary>Lists what breaks the rules of the set, without failing.</summary>
    /// <returns>One line per violation, naming the assembly and the reference, or the class or member, and the rule, ordered by rule, then
    /// by name; empty when the assemblies keep every rule.</returns>
    public IReadOnlyList<string> Violations() =>
    [
        .. ReferenceRules.LayerReferences(_architecture),
        .. ReferenceRules.DomainReferences(_architecture),
        .. ShapeRules.Aggregates(_architecture),
        .. ShapeRules.DomainEvents(_architecture),
        .. ShapeRules.InternalSealed(_architecture),
        .. AuthorizationRules.OneMarker(_architecture),
        .. ReferenceRules.TestingReferences(_architecture),
        .. ContractRules.TypedIds(_architecture, _assemblies),
        .. ContractRules.JobsAndContracts(_architecture),
    ];

    /// <summary>Lists the classes marked <c>[SharedAcrossTenants]</c>, whose tables have no tenant, for review (05 §4).</summary>
    /// <remarks>Create the set with <see cref="YafArchitectureRules.For"/> over the assemblies that declare the app's stored classes,
    /// usually its Infrastructure assembly. The list is not a rule: nothing fails, and an app approves it, for example with
    /// <see cref="Approvals.Verify"/>, so that a new shared table shows up in review.</remarks>
    /// <returns>One line per class, <c>{full name}: {reason}</c>, with <c> (protected data)</c> for a class that declares
    /// <c>ProtectedData = true</c>, ordered by name; empty when no class is marked.</returns>
    /// <example>
    /// <code>
    /// var shared = YafArchitectureRules.For(typeof(CatalogDbContext).Assembly).SharedTables();
    ///
    /// Approvals.Verify(string.Join('\n', shared), "shared-tables");
    /// </code>
    /// </example>
    public IReadOnlyList<string> SharedTables() => [.. SharedTableRules.SharedTables(_architecture)];
}
