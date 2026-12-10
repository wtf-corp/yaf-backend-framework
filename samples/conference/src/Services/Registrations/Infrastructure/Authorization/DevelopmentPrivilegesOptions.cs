using System.ComponentModel.DataAnnotations;
using YAF.Application.Authorization;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Authorization;

/// <summary>
/// The grants of <see cref="DevelopmentPrivilegeSource"/>, bound from the section <c>DevelopmentPrivileges</c>: user id, then tenant id, then the
/// grants, each written as <c>feature.permission</c>. Fixed at startup.
/// </summary>
internal sealed class DevelopmentPrivilegesOptions() : Dictionary<string, Dictionary<string, List<string>>>(StringComparer.OrdinalIgnoreCase),
    IValidatableObject
{
    /// <summary>The configuration section the grants are bound from.</summary>
    public const string Section = "DevelopmentPrivileges";

    /// <summary>Reads a grant written as <c>feature.permission</c>.</summary>
    /// <param name="value">The grant as written in the configuration.</param>
    /// <returns>The grant, or <see langword="null"/> when <paramref name="value"/> is not written as <c>feature.permission</c>.</returns>
    public static PermissionGrant? Parse(string? value) =>
        value?.Split('.') is [{ Length: > 0 } feature, { Length: > 0 } permission] ? new PermissionGrant(feature, permission) : null;

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        Values.SelectMany(tenants => tenants.Values).SelectMany(grants => grants).Any(grant => Parse(grant) is null)
            ? [new ValidationResult($"Every grant under {Section} must be written as feature.permission.")]
            : [];
}
