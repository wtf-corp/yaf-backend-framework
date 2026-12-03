using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>
/// The tenants the current scope may see, read from its execution context: the tenant, the tenants of a widened read scope, and whether a
/// cross-tenant elevation is open. Persistence filters and stamps rows by it; it is read-only, and application code reads the tenant from
/// <see cref="IExecutionContext"/>.
/// </summary>
/// <remarks>
/// <c>AddYafApplication</c> registers it per scope. It reads whichever <see cref="IExecutionContextAccessor"/> the container resolves. Without
/// an execution context it has no tenant and no additional tenants, so a filter built on it matches no row.
/// </remarks>
public interface ITenantScope
{
    /// <summary>Gets the tenant of the current execution context, or <see langword="null"/> when there is no context or it has no tenant.</summary>
    TenantId? TenantId { get; }

    /// <summary>Gets the tenants the current execution context may also read; empty when there is no context or no widened read scope.</summary>
    IReadOnlySet<TenantId> AdditionalTenants { get; }

    /// <summary>Gets whether a cross-tenant elevation is open in the current scope.</summary>
    bool IsCrossTenant { get; }
}
