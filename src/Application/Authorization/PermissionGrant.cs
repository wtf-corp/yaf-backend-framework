namespace YAF.Application.Authorization;

/// <summary>
/// A permission that an <see cref="IPrivilegeSource"/> grants a principal in a tenant: the name of a feature and the name of one of its
/// permissions, as a <see cref="RequiresPermissionAttribute"/> names them.
/// </summary>
/// <param name="Feature">The name of the feature.</param>
/// <param name="Permission">The name of the permission within the feature.</param>
public readonly record struct PermissionGrant(string Feature, string Permission);
