using Microsoft.AspNetCore.Authorization;

namespace YAF.Http.Authorization;

/// <summary>The edge requirement of <see cref="RequirePermissionAttribute"/>, which <see cref="PermissionHandler"/> answers.</summary>
/// <param name="Feature">The name of the feature.</param>
/// <param name="Permission">The name of the permission within the feature.</param>
internal sealed record PermissionRequirement(string Feature, string Permission) : IAuthorizationRequirement;
