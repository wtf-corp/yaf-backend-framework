using ArchUnitArchitecture = ArchUnitNET.Domain.Architecture;

namespace YAF.Testing.Architecture;

/// <summary>
/// Rule 5 of <c>15</c> §4, first half: every request type carries exactly one authorization marker (<c>04</c> §2). A request type is a class
/// implementing <c>IRequest&lt;TResult&gt;</c>, also through <c>ICommand&lt;TResult&gt;</c>, <c>IQuery&lt;TResult&gt;</c> or a base class,
/// or <c>IStreamQuery&lt;TItem&gt;</c>. Abstract classes, which are bases, are not requests; the markers are not inherited, so each
/// concrete request declares its own. The one type left out is the dispatcher's wrapper <c>StreamQueryRequest&lt;TQuery&gt;</c> in
/// <c>YAF.Application</c>, which carries a stream query through the query pipeline: apps never declare it, and the stream query it carries is
/// checked as itself. It is matched by its full name and its assembly's name, so that a request of an app, <c>internal</c> or not, and a
/// request type YAF adds later are checked.
/// </summary>
internal static class AuthorizationRules
{
    private static readonly string[] s_requestContracts = ["YAF.Application.IRequest`1", "YAF.Application.IStreamQuery`1"];

    private const string StreamQueryWrapper = "YAF.Application.Registration.StreamQueryRequest`1";

    private static readonly HashSet<string> s_markers =
    [
        "YAF.Application.Authorization.RequiresPermissionAttribute", "YAF.Application.Authorization.UserScopedAttribute",
        "YAF.Application.Authorization.SystemOnlyAttribute", "YAF.Application.Authorization.AllowAnonymousRequestAttribute",
    ];

    /// <summary>Rule 5: a request type carries exactly one of the four authorization markers.</summary>
    public static IEnumerable<string> OneMarker(ArchUnitArchitecture architecture) =>
        from type in architecture.Classes.OrderBy(type => type.FullName, StringComparer.Ordinal)
        where type.IsAbstract != true
            && !(type.FullName == StreamQueryWrapper && type.Assembly.Name == "YAF.Application")
            && type.ImplementedInterfaces.Any(implemented => s_requestContracts.Contains(implemented.FullName, StringComparer.Ordinal))
        let markers = type.AttributeInstances.Count(instance => s_markers.Contains(instance.Type.FullName))
        where markers != 1
        let subject = markers == 0 ? "has no authorization marker" : $"has {markers} authorization markers"
        select $"{type.FullName} {subject}: a request carries exactly one authorization marker: [RequiresPermission], [UserScoped], "
            + "[SystemOnly] or [AllowAnonymousRequest].";
}
