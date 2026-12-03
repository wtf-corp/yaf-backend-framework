using YAF.Core.Ids;

namespace YAF.Application.Context;

/// <summary>
/// Reads the tenant and the additional tenants from the resolved accessor's current context; no context, no tenant. It is cross-tenant only
/// while the scope's <see cref="Authorization.TenantElevation"/> has an elevation open.
/// </summary>
internal sealed class TenantScope(IExecutionContextAccessor accessor) : ITenantScope
{
    private static readonly IReadOnlySet<TenantId> s_noTenants = new HashSet<TenantId>().AsReadOnly();

    private int _crossTenant;

    public TenantId? TenantId => Current?.TenantId;

    public IReadOnlySet<TenantId> AdditionalTenants => Current?.AdditionalTenants ?? s_noTenants;

    public bool IsCrossTenant => Volatile.Read(ref _crossTenant) == 1;

    private IExecutionContext? Current
    {
        get
        {
            try
            {
                return accessor.Current;
            }
            catch (MissingExecutionContextException)
            {
                return null;
            }
        }
    }

    // Only TenantElevation calls these: false when an elevation is already open.
    internal bool TryBeginCrossTenant() => Interlocked.CompareExchange(ref _crossTenant, 1, 0) == 0;

    internal void EndCrossTenant() => Volatile.Write(ref _crossTenant, 0);
}
