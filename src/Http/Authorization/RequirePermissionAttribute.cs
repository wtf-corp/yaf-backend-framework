using Microsoft.AspNetCore.Authorization;

namespace YAF.Http.Authorization;

/// <summary>
/// Requires, at the edge, that the caller holds a permission in the request's tenant (<c>08</c> §2). Write it by hand only on an endpoint
/// that dispatches no request, such as a file download or a webhook receiver; an endpoint that dispatches a request takes its check from
/// the request's marker. It is enforced by ASP.NET Core authorization, which <c>UseYafHttp</c> installs when authentication was added.
/// </summary>
/// <remarks>
/// A caller without the permission, or a request without a tenant, is answered with <c>403</c>; an anonymous caller is challenged with
/// <c>401</c>. The permission is checked with the app's <see cref="YAF.Application.Authorization.IPermissionEvaluator"/>.
/// </remarks>
/// <example>
/// <code language="csharp">
/// app.MapGet("/sessions/export", [RequirePermission("sessions", "export")] (…) => …);
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = false)]
public sealed class RequirePermissionAttribute : Attribute, IAuthorizationRequirementData
{
    /// <summary>Initializes the attribute with the permission it requires.</summary>
    /// <param name="feature">The name of the feature, as the capability catalogue declares it.</param>
    /// <param name="permission">The name of the permission within the feature.</param>
    /// <exception cref="ArgumentException"><paramref name="feature"/> or <paramref name="permission"/> is empty or white space.</exception>
    public RequirePermissionAttribute(string feature, string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        Feature = feature;
        Permission = permission;
    }

    /// <summary>Gets the name of the feature.</summary>
    public string Feature { get; }

    /// <summary>Gets the name of the permission within the feature.</summary>
    public string Permission { get; }

    /// <inheritdoc/>
    public IEnumerable<IAuthorizationRequirement> GetRequirements()
    {
        yield return new PermissionRequirement(Feature, Permission);
    }
}
