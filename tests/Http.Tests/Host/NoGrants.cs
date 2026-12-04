using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace Http.Tests;

/// <summary>A privilege source that grants nothing, for a host that needs one to start (<c>09</c> §3) and checks no permission.</summary>
internal sealed class NoGrants : IPrivilegeSource
{
    public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlySet<PermissionGrant>>(new HashSet<PermissionGrant>());
}
