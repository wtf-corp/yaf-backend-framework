using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.InboxFixtures;

// Grants courses:enrol to one user in every tenant, and nothing to any other principal.
internal sealed class HolderPrivilegeSource(UserId holder) : IPrivilegeSource
{
    public ValueTask<IReadOnlySet<PermissionGrant>> GetPermissionsAsync(Principal principal, TenantId tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        IReadOnlySet<PermissionGrant> grants = principal.UserId == holder ? new HashSet<PermissionGrant> { new("courses", "enrol") } : [];
        return ValueTask.FromResult(grants);
    }
}
